using OpenSpeaker.Speech.Audio;
using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using System.Diagnostics.CodeAnalysis;
namespace OpenSpeaker.Processing.Queue
{
	internal sealed class TtsQueueService : ITtsQueue, IDisposable
	{
		private readonly LinkedList<TtsQueueItem> _queue = new();
		private readonly object _queueLock = new();
		private readonly SemaphoreSlim _signal = new(0);
		private readonly TtsSynthesizer _synthesizer;
		private readonly PlaybackCoordinator _playback;
		private readonly Func<IAudioPlayer> _playerFactory;
		private readonly SettingsRepository _settingsRepo;
		private readonly ExtensionManager? _extensions;
		private readonly CancellationTokenSource _cts = new();
		private readonly object _pauseLock = new();
		private readonly IAppLogger? _logger;
		private Task _pregenTail = Task.CompletedTask;
		private readonly object _pregenLock = new();
		private CancellationTokenSource _clearCts = new();

		public event EventHandler<QueueItemEventArgs>? ItemQueued;
		public event EventHandler<QueueItemEventArgs>? ItemStarted;
		public event EventHandler<QueueItemEventArgs>? ItemSynthesized;
		public event EventHandler<QueueItemEventArgs>? ItemPlaying;
		public event EventHandler<QueueItemEventArgs>? ItemCompleted;

		public bool IsPaused { get; private set; }
		public int Count
		{
			get
			{
				lock (_queueLock)
				{
					return _queue.Count;
				}
			}
		}
		public (string VoiceId, string EngineId) LastUsedVoice => _synthesizer.LastUsedVoice;

		public TtsQueueService(
			TtsSynthesizer synthesizer,
			PlaybackCoordinator playback,
			Func<IAudioPlayer> playerFactory,
			SettingsRepository settingsRepo,
			ExtensionManager? extensions = null,
			IAppLogger? logger = null)
		{
			_synthesizer = synthesizer;
			_playback = playback;
			_playerFactory = playerFactory;
			_settingsRepo = settingsRepo;
			_extensions = extensions;
			_logger = logger;

			_ = Task.Run(ProcessLoop);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task ProcessLoop()
		{
			while (!_cts.IsCancellationRequested)
			{
				try
				{
					await _signal.WaitAsync(_cts.Token).ConfigureAwait(true);
				}
				catch (OperationCanceledException)
				{
					break;
				}
				catch (ObjectDisposedException)
				{
					break;
				}

				TtsQueueItem? item = await TakeNextWhenUnpausedAsync().ConfigureAwait(true);
				if (item == null)
				{
					continue;
				}

				try
				{
					CancellationToken clearToken = Volatile.Read(ref _clearCts).Token;
					AppSettings settings = _settingsRepo.GetSettings();
					switch (settings.QueueMode)
					{
						case QueueModes.Simultaneous:
							_ = Task.Run(() => ProcessItem(item, _playerFactory(), clearToken));
							break;

						case QueueModes.PreGenerated:
							TtsQueueItem capturedItem = item;
							Task<SynthesisResult?> synthTask = SynthesizeItemAsync(capturedItem, clearToken);
							Task prevTail;
							lock (_pregenLock)
							{
								prevTail = _pregenTail;
							}

							Task tail = Task.Run(async () =>
							{
								try { await prevTail.ConfigureAwait(true); } catch { }
								try
								{
									SynthesisResult? result = await synthTask.ConfigureAwait(true);
									if (result != null)
									{
										await PlaySynthesisResultAsync(result, null, clearToken).ConfigureAwait(true);
									}
								}
								catch (Exception ex)
								{
									_logger?.Error($"PreGenerated playback failed: {ex.Message}");
								}
							});
							lock (_pregenLock)
							{
								if (!clearToken.IsCancellationRequested)
								{
									_pregenTail = tail;
								}
							}

							break;

						default:
							await ProcessItem(item, null, clearToken).ConfigureAwait(true);
							break;
					}
				}
				catch (Exception ex)
				{
					_logger?.Error($"TTS queue item failed: {ex.Message}");
				}
			}
		}

		private async Task<TtsQueueItem?> TakeNextWhenUnpausedAsync()
		{
			while (!_cts.IsCancellationRequested)
			{
				lock (_pauseLock)
				{
					if (!IsPaused)
					{
						lock (_queueLock)
						{
							if (_queue.First == null)
							{
								return null;
							}

							TtsQueueItem item = _queue.First.Value;
							_queue.RemoveFirst();
							return item;
						}
					}
				}

				await Task.Delay(100).ConfigureAwait(true);
			}

			return null;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: a failing subscriber must not break the queue.")]
		private void Raise(EventHandler<QueueItemEventArgs>? handler, QueueItemEventArgs args)
		{
			if (handler == null)
			{
				return;
			}

			foreach (EventHandler<QueueItemEventArgs> subscriber in handler.GetInvocationList().Cast<EventHandler<QueueItemEventArgs>>())
			{
				try
				{
					subscriber(this, args);
				}
				catch (Exception ex)
				{
					_logger?.Error($"TTS queue event subscriber failed: {ex.Message}");
				}
			}
		}

		private List<TtsQueueItem> RemoveWhere(Func<TtsQueueItem, bool> predicate)
		{
			List<TtsQueueItem> removed = [];
			lock (_queueLock)
			{
				LinkedListNode<TtsQueueItem>? node = _queue.First;
				while (node != null)
				{
					LinkedListNode<TtsQueueItem>? next = node.Next;
					if (predicate(node.Value))
					{
						removed.Add(node.Value);
						_queue.Remove(node);
					}

					node = next;
				}
			}

			return removed;
		}

		private async Task<SynthesisResult?> SynthesizeItemAsync(TtsQueueItem item, CancellationToken clearToken = default)
		{
			SynthesisResult? result = await _synthesizer.SynthesizeAsync(
				item,
				() => Raise(ItemStarted, new QueueItemEventArgs { Item = item }),
				clearToken).ConfigureAwait(true);

			if (result == null || clearToken.IsCancellationRequested)
			{
				Raise(ItemCompleted, new QueueItemEventArgs { Item = item });
				return null;
			}

			Raise(ItemSynthesized, new QueueItemEventArgs
			{
				Item = item,
				OutputFilePath = result.SavedPath,
				Duration = result.Audio.Duration,
			});

			return result;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task PlaySynthesisResultAsync(SynthesisResult result, IAudioPlayer? playerOverride, CancellationToken clearToken = default)
		{
			AppSettings settings = _settingsRepo.GetSettings();
			try
			{
				bool suppressPlayback = result.Item.IsSilent || clearToken.IsCancellationRequested;
				if (!suppressPlayback && _extensions is { HasBeforeSpeakHooks: true } && !result.Audio.IsEmpty)
				{
					string wavBase64 = result.Audio.ToWavBase64();
					string? action = await _extensions.InvokeBeforeSpeakAsync(result.Item.UserId, result.Item.Username, wavBase64).ConfigureAwait(true);
					if (string.Equals(action, "mute", StringComparison.OrdinalIgnoreCase))
					{
						suppressPlayback = true;
					}
				}

				_logger?.Info($"QUEUE :: IsSilent={result.Item.IsSilent} DisableAudioOutput={settings.DisableAudioOutput}");
				if (!suppressPlayback && !settings.DisableAudioOutput)
				{
					while (IsPaused && !_cts.IsCancellationRequested)
					{
						await Task.Delay(100, CancellationToken.None).ConfigureAwait(true);
					}

					if (!_cts.IsCancellationRequested && !clearToken.IsCancellationRequested)
					{
						Raise(ItemPlaying, new QueueItemEventArgs
						{
							Item = result.Item,
							OutputFilePath = result.SavedPath,
							Duration = result.Audio.Duration,
						});
						await _playback.PlayAsync(result.Item, result.Audio, result.DeviceId, settings.ApplicationVolume, playerOverride).ConfigureAwait(true);
					}
				}

				Raise(ItemCompleted, new QueueItemEventArgs
				{
					Item = result.Item,
					OutputFilePath = result.SavedPath,
					Duration = result.Audio.Duration,
				});
			}
			catch (Exception ex)
			{
				_logger?.Error($"TTS playback failed: {ex.Message}");
				Raise(ItemCompleted, new QueueItemEventArgs { Item = result.Item });
			}
			finally
			{
				playerOverride?.Dispose();
			}
		}

		private async Task ProcessItem(TtsQueueItem item, IAudioPlayer? playerOverride, CancellationToken clearToken = default)
		{
			SynthesisResult? result = await SynthesizeItemAsync(item, clearToken).ConfigureAwait(true);
			if (result != null)
			{
				await PlaySynthesisResultAsync(result, playerOverride, clearToken).ConfigureAwait(true);
			}
			else
			{
				playerOverride?.Dispose();
			}
		}

		public void Enqueue(TtsQueueItem item)
		{
			lock (_queueLock)
			{
				_ = _queue.AddLast(item);
			}

			_ = _signal.Release();
			Raise(ItemQueued, new QueueItemEventArgs { Item = item });
		}
		public void Pause() { lock (_pauseLock) { IsPaused = true; } }
		public void Resume() { lock (_pauseLock) { IsPaused = false; } }
		public void Clear()
		{
			List<TtsQueueItem> dropped = RemoveWhere(_ => true);

			CancellationTokenSource oldCts = Interlocked.Exchange(ref _clearCts, new CancellationTokenSource());
			lock (_pregenLock)
			{
				_pregenTail = Task.CompletedTask;
			}

			oldCts.Cancel();
			_playback.Stop();
			foreach (TtsQueueItem item in dropped)
			{
				Raise(ItemCompleted, new QueueItemEventArgs { Item = item });
			}
		}
		public void Stop()
		{
			_playback.Stop();
		}

		public void StopUser(string userId)
		{
			_playback.StopUser(userId);
		}

		public void SkipUser(string userId)
		{
			_ = RemoveWhere(item => item.UserId == userId);
		}

		public IReadOnlyList<TtsQueueItem> GetPlayingItems()
		{
			return _playback.GetPlayingItems();
		}

		public IReadOnlyList<TtsQueueItem> GetQueuedItems()
		{
			lock (_queueLock)
			{
				return [.. _queue];
			}
		}

		public bool StopId(string speechId)
		{
			return _playback.StopId(speechId);
		}

		public bool RemoveId(string speechId)
		{
			return RemoveWhere(item => item.SpeechId == speechId).Count > 0;
		}

		public void Dispose()
		{
			_cts.Cancel();
			_cts.Dispose();
			_signal.Dispose();
			_clearCts.Dispose();
		}
	}
}
