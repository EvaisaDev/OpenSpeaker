using System.Diagnostics.CodeAnalysis;
using System.IO;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Import;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Infrastructure.Input;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Integrations.Extensions
{
	internal sealed class ExtensionManager : IDisposable
	{
		private static readonly TimeSpan TickInterval = TimeSpan.FromMilliseconds(16);

		private readonly DatabaseContext _db;
		private readonly KeybindService? _keybinds;
		private readonly IAppLogger? _logger;
		private volatile List<LuaExtension> _extensions = [];
		private Func<string, Task>? _chatSender;
		private Func<string, int, string, Task<bool>>? _timeoutSender;
		private Func<string, Task>? _soundPlayer;
		private Func<List<QueueEntryInfo>>? _getPlayingQueueItems;
		private Func<List<QueueEntryInfo>>? _getQueuedItems;
		private Func<string, bool>? _stopQueueItem;
		private Func<string, bool>? _removeQueueItem;
		private Action<string>? _wsBroadcaster;
		private CancellationTokenSource? _loopCts;
		private Task? _loopTask;

		public static string ExtensionsDirectory =>
			Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "extensions");

		public IReadOnlyList<LuaExtension> Extensions => _extensions;

		public IEnumerable<LuaTtsEngine> SpeechEngines =>
			_extensions.SelectMany(e => e.SpeechEngines);

		public ExtensionManager(DatabaseContext db, KeybindService? keybinds = null, IAppLogger? logger = null)
		{
			_db = db;
			_keybinds = keybinds;
			_logger = logger;
			LoadAll();
		}

		public void Reload()
		{
			List<LuaExtension> old = _extensions;
			LoadAll();
			foreach (LuaExtension e in old)
			{
				e.Dispose();
			}

			StartUpdateLoop();
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private void LoadAll()
		{
			List<LuaExtension> loaded = [];
			_logger?.Info($"[ExtensionManager] LoadAll called, directory: {ExtensionsDirectory}");
			if (!Directory.Exists(ExtensionsDirectory))
			{
				_logger?.Warn($"[ExtensionManager] Extensions directory does not exist: {ExtensionsDirectory}");
				_extensions = loaded;
				return;
			}

			string[] dirs = Directory.GetDirectories(ExtensionsDirectory);
			_logger?.Info($"[ExtensionManager] Found {dirs.Length} subdirectories in extensions folder");

			foreach (string dir in dirs)
			{
				string mainLua = Path.Combine(dir, "main.lua");
				if (!File.Exists(mainLua))
				{
					_logger?.Info($"[ExtensionManager] Skipping {dir} - no main.lua found");
					continue;
				}

				try
				{
					_logger?.Info($"[ExtensionManager] Loading extension from {mainLua}");
					LuaExtension ext = Task.Run(() => LuaExtension.CreateAsync(mainLua, _logger)).GetAwaiter().GetResult();
					_logger?.Info($"[ExtensionManager] Loaded extension {ext.ExtensionId} ({ext.DisplayName}), speech engines: [{string.Join(", ", ext.SpeechEngines.Select(e => e.EngineId))}]");
					ExtensionSettings saved = _db.ExtensionSettings.FindOne(s => s.ExtensionId == ext.ExtensionId);
					if (saved?.Values is { Count: > 0 })
					{
						ext.SetSettings(saved.Values);
					}

					loaded.Add(ext);
				}
				catch (Exception ex)
				{
					_logger?.Error($"[Extensions] Failed to load extension from {dir}: {ex.Message}");
				}
			}

			foreach (LuaExtension e in loaded)
			{
				e.SetChatSender(_chatSender);
				e.SetTimeoutSender(_timeoutSender);
				e.SetSoundPlayer(_soundPlayer);
				e.SetGetPlayingQueueItems(_getPlayingQueueItems);
				e.SetGetQueuedItems(_getQueuedItems);
				e.SetStopQueueItem(_stopQueueItem);
				e.SetRemoveQueueItem(_removeQueueItem);
				e.SetWsBroadcaster(_wsBroadcaster);
				e.SetKeybinds(_keybinds);
				string extensionId = e.ExtensionId;
				e.SetSettingsSaver(values => PersistSettings(extensionId, values));
				e.SetAliasLister(ListAliasNames);
				e.SetStorage(
					key => StorageGet(extensionId, key),
					(key, value) => StorageSet(extensionId, key, value),
					key => StorageDelete(extensionId, key));
			}
			_extensions = loaded;
			_logger?.Info($"[ExtensionManager] LoadAll complete, total speech engines registered: [{string.Join(", ", SpeechEngines.Select(e => e.EngineId))}]");
		}

		public void SetChatSender(Func<string, Task>? sender)
		{
			_chatSender = sender;
			foreach (LuaExtension e in _extensions)
			{
				e.SetChatSender(sender);
			}
		}

		public void SetTimeoutSender(Func<string, int, string, Task<bool>>? sender)
		{
			_timeoutSender = sender;
			foreach (LuaExtension e in _extensions)
			{
				e.SetTimeoutSender(sender);
			}
		}

		public void SetSoundPlayer(Func<string, Task>? player)
		{
			_soundPlayer = player;
			foreach (LuaExtension e in _extensions)
			{
				e.SetSoundPlayer(player);
			}
		}

		public void SetGetPlayingQueueItems(Func<List<QueueEntryInfo>>? getter)
		{
			_getPlayingQueueItems = getter;
			foreach (LuaExtension e in _extensions)
			{
				e.SetGetPlayingQueueItems(getter);
			}
		}

		public void SetGetQueuedItems(Func<List<QueueEntryInfo>>? getter)
		{
			_getQueuedItems = getter;
			foreach (LuaExtension e in _extensions)
			{
				e.SetGetQueuedItems(getter);
			}
		}

		public void SetStopQueueItem(Func<string, bool>? fn)
		{
			_stopQueueItem = fn;
			foreach (LuaExtension e in _extensions)
			{
				e.SetStopQueueItem(fn);
			}
		}

		public void SetRemoveQueueItem(Func<string, bool>? fn)
		{
			_removeQueueItem = fn;
			foreach (LuaExtension e in _extensions)
			{
				e.SetRemoveQueueItem(fn);
			}
		}

		public void SetWsBroadcaster(Action<string>? broadcaster)
		{
			_wsBroadcaster = broadcaster;
			foreach (LuaExtension e in _extensions)
			{
				e.SetWsBroadcaster(broadcaster);
			}
		}

		public void StartUpdateLoop()
		{
			if (_loopCts != null)
			{
				return;
			}

			if (!_extensions.Any(e => e.NeedsTick))
			{
				return;
			}

			_keybinds?.Install();
			_loopCts = new CancellationTokenSource();
			_loopTask = Task.Run(() => RunUpdateLoopAsync(_loopCts.Token));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task RunUpdateLoopAsync(CancellationToken ct)
		{
			while (!ct.IsCancellationRequested)
			{
				try
				{
					_keybinds?.Tick();
					foreach (LuaExtension ext in _extensions)
					{
						if (ext.HasUpdate)
						{
							await ext.UpdateAsync().ConfigureAwait(true);
						}
					}
				}
				catch (Exception ex) { _logger?.Error($"[ExtensionManager] Update loop error: {ex.Message}"); }

				try { await Task.Delay(TickInterval, ct).ConfigureAwait(true); }
				catch (OperationCanceledException) { break; }
			}
		}

		private string? StorageGet(string extensionId, string key)
		{
			return _db.ExtensionData.FindOne(d => d.ExtensionId == extensionId && d.Key == key)?.Value;
		}

		private void StorageSet(string extensionId, string key, string value)
		{
			ExtensionData? existing = _db.ExtensionData.FindOne(d => d.ExtensionId == extensionId && d.Key == key);
			if (existing is null)
			{
				_ = _db.ExtensionData.Insert(new ExtensionData { ExtensionId = extensionId, Key = key, Value = value });
			}
			else
			{
				existing.Value = value;
				_ = _db.ExtensionData.Update(existing);
			}
		}

		private void StorageDelete(string extensionId, string key)
		{
			_ = _db.ExtensionData.DeleteMany(d => d.ExtensionId == extensionId && d.Key == key);
		}

		public void SaveSettings(string extensionId, Dictionary<string, string> values)
		{
			_extensions.FirstOrDefault(e => e.ExtensionId == extensionId)?.SetSettings(values);
			PersistSettings(extensionId, values);
		}

		private void PersistSettings(string extensionId, Dictionary<string, string> values)
		{
			ExtensionSettings existing = _db.ExtensionSettings.FindOne(s => s.ExtensionId == extensionId)
				?? new ExtensionSettings { ExtensionId = extensionId };
			existing.Values = values;
			_ = _db.ExtensionSettings.Upsert(existing);
		}

		public bool HasMessageFilters => _extensions.Any(e => e.HasMessageFilter);

		public bool HasChatObservers => _extensions.Any(e => e.HasChatObserver);

		public async Task ObserveMessageAsync(MessageFilterContext ctx, string message)
		{
			List<LuaExtension> snapshot = _extensions;
			foreach (LuaExtension? ext in snapshot.Where(e => e.HasChatObserver))
			{
				await ext.ObserveMessageAsync(ctx, message).ConfigureAwait(true);
			}
		}

		public async Task<string> ProcessMessageAsync(MessageFilterContext ctx, string message)
		{
			List<LuaExtension> snapshot = _extensions;
			foreach (LuaExtension? ext in snapshot.Where(e => e.HasMessageFilter))
			{
				message = await ext.ProcessMessageAsync(ctx, message).ConfigureAwait(true);
			}

			return message;
		}

		public bool HasBeforeSpeakHooks => _extensions.Any(e => e.HasBeforeSpeak);

		public async Task<string?> InvokeBeforeSpeakAsync(string userId, string username, string audioBase64Wav)
		{
			List<LuaExtension> snapshot = _extensions;
			foreach (LuaExtension? ext in snapshot.Where(e => e.HasBeforeSpeak))
			{
				string? action = await ext.InvokeBeforeSpeakAsync(userId, username, audioBase64Wav).ConfigureAwait(true);
				if (!string.IsNullOrEmpty(action))
				{
					return action;
				}
			}
			return null;
		}

		public bool HasTransformAudioHooks => _extensions.Any(e => e.HasTransformAudio);

		private IReadOnlyList<string> ListAliasNames()
		{
			return [.. _db.VoiceAliases.FindAll().Select(a => a.Name).Where(n => !string.IsNullOrWhiteSpace(n)).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
		}

		public async Task<Speech.TTS.AudioData> TransformAudioAsync(string userId, string username, string alias, Speech.TTS.AudioData audio)
		{
			List<LuaExtension> snapshot = _extensions;
			foreach (LuaExtension? ext in snapshot.Where(e => e.HasTransformAudio))
			{
				AudioData? transformed = await ext.InvokeTransformAudioAsync(userId, username, alias, audio).ConfigureAwait(true);
				if (transformed is not null)
				{
					audio = transformed;
				}
			}
			return audio;
		}

		public bool HasWsCommandHandlers => _extensions.Any(e => e.HasWsCommand);

		public async Task<JToken?> DispatchWsCommandAsync(string command, JObject data)
		{
			List<LuaExtension> snapshot = _extensions;
			foreach (LuaExtension? ext in snapshot.Where(e => e.HasWsCommand))
			{
				JToken? result = await ext.HandleWsCommandAsync(command, data).ConfigureAwait(true);
				if (result is not null)
				{
					return result;
				}
			}
			return null;
		}

		public IReadOnlyList<ExtAuthField> GetAuthFields(string engineId)
		{
			return SpeechEngines.FirstOrDefault(e => e.EngineId == engineId)?.AuthFields ?? [];
		}

		public string GetDisplayName(string engineId)
		{
			return SpeechEngines.FirstOrDefault(e => e.EngineId == engineId)?.DisplayName ?? engineId;
		}

		public MigrationData CollectMigrationData()
		{
			Dictionary<string, string> voiceRemap = new(StringComparer.OrdinalIgnoreCase);
			Dictionary<string, MigrationEngineConfig> engineConfigs = new(StringComparer.OrdinalIgnoreCase);
			foreach (LuaExtension ext in _extensions)
			{
				foreach (KeyValuePair<string, string> kvp in ext.MigrationVoiceRemap)
				{
					voiceRemap[kvp.Key] = kvp.Value;
				}

				foreach (KeyValuePair<string, MigrationEngineConfig> kvp in ext.MigrationEngineConfigs)
				{
					engineConfigs[kvp.Key] = kvp.Value;
				}
			}
			return new MigrationData(voiceRemap, engineConfigs);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public void Dispose()
		{
			_loopCts?.Cancel();
			try { _ = (_loopTask?.Wait(TimeSpan.FromSeconds(2))); } catch { }
			_loopCts?.Dispose();
			_loopCts = null;

			List<LuaExtension> old = _extensions;
			_extensions = [];
			foreach (LuaExtension e in old)
			{
				e.Dispose();
			}
		}
	}
}
