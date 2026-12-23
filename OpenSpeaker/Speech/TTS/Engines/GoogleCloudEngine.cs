using System.IO;
using System.Collections.Concurrent;
using Google.Cloud.TextToSpeech.V1;
using Grpc.Core;
using NAudio.Wave;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class GoogleCloudEngine : ITtsEngine
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("pitch", "Pitch (st)", -20, 20, 0.5, 0),
			EngineParameterDef.Slider("speaking_rate", "Rate", 0.25, 4.0, 0.05, 1.0),
			EngineParameterDef.Slider("volume_gain_db", "Volume (dB)", -16, 16, 0.5, 0)
		];

		private TextToSpeechClient? _client;
		private string _serviceAccountPath = string.Empty;
		private readonly ConcurrentDictionary<string, byte> _noPitchVoices = new(StringComparer.OrdinalIgnoreCase);

		public string EngineId => EngineIds.GoogleCloud;
		public bool IsConfigured => !string.IsNullOrEmpty(_serviceAccountPath) && File.Exists(_serviceAccountPath);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_serviceAccountPath = obj["serviceAccountJsonPath"]?.ToString() ?? string.Empty;
			if (IsConfigured)
			{
				_client = new TextToSpeechClientBuilder { CredentialsPath = _serviceAccountPath }.Build();
			}
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured || _client == null)
			{
				return AudioData.Empty;
			}

			string[] parts = voiceId.Split('|');
			string voiceName = parts[0];
			string languageCode = parts.Length > 1 ? parts[1] : "en-US";

			double pitch = parameters.Dbl("pitch", 0);
			bool supportsPitch = !_noPitchVoices.ContainsKey(voiceName);

			try
			{
				return await SynthesizeInternalAsync(voiceName, languageCode, text, parameters, supportsPitch && pitch != 0 ? pitch : null).ConfigureAwait(true);
			}
			catch (RpcException ex) when (ex.StatusCode == StatusCode.InvalidArgument && ex.Status.Detail.Contains("pitch", StringComparison.Ordinal))
			{
				_ = _noPitchVoices.TryAdd(voiceName, 0);
				return await SynthesizeInternalAsync(voiceName, languageCode, text, parameters, null).ConfigureAwait(true);
			}
		}

		private async Task<AudioData> SynthesizeInternalAsync(string voiceName, string languageCode, string text, SynthParams parameters, double? pitch)
		{
			AudioConfig audioConfig = new()
			{
				AudioEncoding = AudioEncoding.Linear16,
				SpeakingRate = parameters.Dbl("speaking_rate", 1.0),
				VolumeGainDb = parameters.Dbl("volume_gain_db", 0)
			};
			if (pitch.HasValue)
			{
				audioConfig.Pitch = pitch.Value;
			}

			SynthesizeSpeechRequest request = new()
			{
				Input = new SynthesisInput { Text = text },
				Voice = new VoiceSelectionParams { Name = voiceName, LanguageCode = languageCode },
				AudioConfig = audioConfig
			};

			SynthesizeSpeechResponse response = await _client!.SynthesizeSpeechAsync(request).ConfigureAwait(true);
			return new AudioData
			{
				Samples = response.AudioContent.ToByteArray(),
				Format = new WaveFormat(24000, 16, 1)
			};
		}

		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured || _client == null)
			{
				return [];
			}

			ListVoicesResponse response = await _client.ListVoicesAsync(new ListVoicesRequest()).ConfigureAwait(true);
			return [.. response.Voices.Select(v => new VoiceInfo
			{
				Id = $"{v.Name}|{v.LanguageCodes.FirstOrDefault() ?? "en-US"}",
				Name = v.Name,
				Locale = v.LanguageCodes.FirstOrDefault() ?? string.Empty,
				Gender = v.SsmlGender.ToString()
			})];
		}

		public void Dispose() { }
	}
}
