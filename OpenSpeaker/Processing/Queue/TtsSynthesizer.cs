using System.Diagnostics.CodeAnalysis;
using OpenSpeaker.Speech.Audio;
using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Text;
using OpenSpeaker.Speech.TTS;
using OpenSpeaker.Services.Users;
namespace OpenSpeaker.Processing.Queue
{
	internal sealed record SynthesisResult(TtsQueueItem Item, AudioData Audio, string DeviceId, string? SavedPath);

	internal sealed class TtsSynthesizer(
		VoiceResolver resolver,
		SettingsRepository settingsRepo,
		UserService userService,
		ExtensionManager? extensions = null,
		IAppLogger? logger = null,
		VoiceSwitchParser? switchParser = null,
		WordDictionaryApplier? wordDictionary = null)
	{
		private readonly VoiceResolver _resolver = resolver;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly UserService _userService = userService;
		private readonly ExtensionManager? _extensions = extensions;
		private readonly VoiceSwitchParser? _switchParser = switchParser;
		private readonly WordDictionaryApplier? _wordDictionary = wordDictionary;
		private readonly IAppLogger? _logger = logger;
		private (string VoiceId, string EngineId) _lastUsedVoice;

		public (string VoiceId, string EngineId) LastUsedVoice => _lastUsedVoice;

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<SynthesisResult?> SynthesizeAsync(TtsQueueItem item, Action onStarted, CancellationToken cancellationToken = default)
		{
			AppSettings settings = _settingsRepo.GetSettings();

			ResolvedVoice? resolved = _resolver.Resolve(item, settings);
			if (resolved == null)
			{
				_logger?.Info($"QUEUE :: No voice resolved for '{item.Text}' (alias='{item.VoiceAliasName}') - dropped");
				return null;
			}

			ITtsEngine engine = resolved.Engine;
			string voiceId = resolved.VoiceId;
			SynthParams synthParams = resolved.Params;
			string deviceId = resolved.DeviceId;
			string aliasName = resolved.AliasName;

			_lastUsedVoice = (voiceId, engine.EngineId);
			if (!string.IsNullOrEmpty(item.UserId) && !string.IsNullOrEmpty(voiceId))
			{
				_userService.AddPastVoiceAsync(item.UserId, voiceId, engine.EngineId).Forget(_logger, "AddPastVoice");
			}

			_logger?.Info($"QUEUE :: Processing '{item.Text}' engine={engine.EngineId} voiceId='{voiceId}' device='{deviceId}'");
			List<(ResolvedVoice Voice, string Text)> segments = BuildSegments(item, resolved, settings);
			if (segments.Count > 1)
			{
				_logger?.Info($"QUEUE :: Voice switches split message into {segments.Count} segments: {string.Join(" | ", segments.Select(s => $"[{s.Voice.AliasName}] {s.Text}"))}");
			}

			onStarted();

			using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
			if (settings.SynthesisTimeoutSeconds > 0)
			{
				timeoutCts.CancelAfter(TimeSpan.FromSeconds(settings.SynthesisTimeoutSeconds));
			}

			try
			{
				List<AudioData> clips = [];
				foreach ((ResolvedVoice Voice, string Text) segment in segments)
				{
					AudioData clip = await SynthesizeSegmentAsync(item, segment.Voice, segment.Text, timeoutCts.Token).ConfigureAwait(true);
					if (!clip.IsEmpty)
					{
						clips.Add(clip);
					}
				}
				_logger?.Info($"QUEUE :: Synthesis done. Clips={clips.Count}");

				AudioData audio = AudioMerger.Concat(clips);
				if (audio.IsEmpty)
				{
					return null;
				}

				string? savedPath = null;
				if (settings.SaveTts && !string.IsNullOrEmpty(settings.SaveTtsFolder))
				{
					List<string> paramValues = [.. engine.GetParameters().Select(p => synthParams.Str(p.Key, p.Default))];
					savedPath = WavFileSaver.Save(audio, settings.SaveTtsFolder,
						paramValues, aliasName,
						string.IsNullOrEmpty(item.Username) ? null : item.Username);
				}

				return new SynthesisResult(item, audio, deviceId, savedPath);
			}
			catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
			{
				_logger?.Error($"QUEUE :: Synthesis timed out after {settings.SynthesisTimeoutSeconds}s for engine {engine.EngineId} voiceId='{voiceId}', dropping '{item.Text}'");
				return null;
			}
			catch (OperationCanceledException)
			{
				_logger?.Info($"QUEUE :: Synthesis cancelled for '{item.Text}'");
				return null;
			}
			catch (Exception ex)
			{
				_logger?.Error($"TTS synthesis failed for engine {engine.EngineId}: {ex.Message}");
				return null;
			}
		}

		private List<(ResolvedVoice Voice, string Text)> BuildSegments(TtsQueueItem item, ResolvedVoice initial, AppSettings settings)
		{
			return _switchParser == null
				? [(initial, item.Text)]
				: [.. _switchParser.Split(item.Text, item.Username).Select(s => (s.AliasName == null ? initial : _resolver.ResolveAlias(s.AliasName, settings), s.Text))];
		}

		[SuppressMessage("Globalization", "CA1308", Justification = "The voice option explicitly requests lowercase text.")]
		private async Task<AudioData> SynthesizeSegmentAsync(TtsQueueItem item, ResolvedVoice voice, string text, CancellationToken cancellationToken)
		{
			string withDictionary = _wordDictionary?.Apply(text, voice.AliasName) ?? text;
			string input = voice.LowercaseText ? withDictionary.ToLowerInvariant() : withDictionary;
			AudioData audio = await voice.Engine.SynthesizeAsync(input, voice.VoiceId, voice.Params).WaitAsync(cancellationToken).ConfigureAwait(true);
			if (audio.IsEmpty)
			{
				return audio;
			}

			if (_extensions is { HasTransformAudioHooks: true })
			{
				audio = await _extensions.TransformAudioAsync(item.UserId, item.Username, voice.AliasName ?? string.Empty, audio).WaitAsync(cancellationToken).ConfigureAwait(true);
				if (audio.IsEmpty)
				{
					return audio;
				}
			}

			return AudioGain.Apply(audio, voice.Volume);
		}
	}
}
