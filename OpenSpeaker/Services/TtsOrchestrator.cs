using OpenSpeaker.Data;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Processing.Text;
namespace OpenSpeaker.Services
{
	internal sealed class TtsOrchestrator(ITtsQueue queue, SettingsRepository settingsRepo, MessageSanitizer sanitizer) : ITtsOrchestrator
	{
		private readonly ITtsQueue _queue = queue;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly MessageSanitizer _sanitizer = sanitizer;

		public bool IsEnabled => _settingsRepo.GetSettings().Enabled;

		public async Task<string?> SpeakAsync(string text, string voiceAliasName, bool applyBadWordFilter = true, bool silent = false, bool delay = false, Action<string>? onQueued = null)
		{
			AppSettings settings = _settingsRepo.GetSettings();
			if (!settings.Enabled)
			{
				return null;
			}

			string sanitized = applyBadWordFilter ? _sanitizer.Sanitize(text, true) : text;
			if (string.IsNullOrWhiteSpace(sanitized))
			{
				return null;
			}

			string? resultPath = null;
			TtsQueueItem item = new()
			{
				Text = sanitized,
				VoiceAliasName = voiceAliasName,
				IsSilent = silent
			};
			onQueued?.Invoke(item.SpeechId);

			if (delay)
			{
				TaskCompletionSource<string?> tcs = new();
				void handler(object? s, QueueItemEventArgs e)
				{
					if (e.Item == item)
					{
						_queue.ItemCompleted -= handler;
						_ = tcs.TrySetResult(e.OutputFilePath);
					}
				}

				_queue.ItemCompleted += handler;
				_queue.Enqueue(item);

				Task timeoutTask = Task.Delay(TimeSpan.FromSeconds(Core.Constants.SpeakTimeoutSeconds));
				Task completedTask = await Task.WhenAny(tcs.Task, timeoutTask).ConfigureAwait(true);
				resultPath = completedTask == tcs.Task ? await tcs.Task.ConfigureAwait(true) : null;
			}
			else
			{
				_queue.Enqueue(item);
			}

			return resultPath;
		}

		public void Pause()
		{
			_queue.Pause();
		}

		public void Resume()
		{
			_queue.Resume();
		}

		public void Clear()
		{
			_queue.Clear();
		}

		public void Stop()
		{
			_queue.Stop();
		}

		public void SetEnabled(bool enabled)
		{
			_settingsRepo.Update(s => s.Enabled = enabled);
		}
	}
}
