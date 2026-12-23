using Microsoft.CognitiveServices.Speech;
using NAudio.Wave;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class AzureEngine : ITtsEngine
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("pitch", "Pitch (st)", -6, 6, 1, 0),
			EngineParameterDef.Slider("rate", "Rate (%)", -50, 100, 5, 0)
		];

		private string _subscriptionKey = string.Empty;
		private string _region = string.Empty;

		public string EngineId => EngineIds.Azure;
		public bool IsConfigured => !string.IsNullOrEmpty(_subscriptionKey) && !string.IsNullOrEmpty(_region);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_subscriptionKey = obj["subscriptionKey"]?.Value<string>() ?? string.Empty;
			_region = obj["region"]?.Value<string>() ?? string.Empty;
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured)
			{
				return AudioData.Empty;
			}

			int pitch = parameters.Int("pitch", 0);
			int rate = parameters.Int("rate", 0);
			SpeechConfig config = SpeechConfig.FromSubscription(_subscriptionKey, _region);
			config.SpeechSynthesisVoiceName = voiceId;
			config.SetSpeechSynthesisOutputFormat(SpeechSynthesisOutputFormat.Raw16Khz16BitMonoPcm);

			string[] parts = voiceId.Split('-');
			string locale = parts.Length >= 2 ? $"{parts[0]}-{parts[1]}" : "en-US";
			string pitchStr = pitch >= 0 ? $"+{pitch}st" : $"{pitch}st";
			string rateStr = rate >= 0 ? $"+{rate}%" : $"{rate}%";
			string ssml = $"<speak version='1.0' xmlns='http://www.w3.org/2001/10/synthesis' xml:lang='{locale}'>" +
					   $"<voice name='{voiceId}'><prosody pitch='{pitchStr}' rate='{rateStr}'>" +
					   $"{System.Security.SecurityElement.Escape(text)}</prosody></voice></speak>";

			using SpeechSynthesizer synthesizer = new(config, null);
			using SpeechSynthesisResult result = await synthesizer.SpeakSsmlAsync(ssml).ConfigureAwait(true);

			return result.Reason == ResultReason.SynthesizingAudioCompleted
				? new AudioData
				{
					Samples = result.AudioData,
					Format = new WaveFormat(16000, 16, 1)
				}
				: AudioData.Empty;
		}

		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured)
			{
				return [];
			}

			SpeechConfig config = SpeechConfig.FromSubscription(_subscriptionKey, _region);
			using SpeechSynthesizer synthesizer = new(config, null);
			using SynthesisVoicesResult result = await synthesizer.GetVoicesAsync().ConfigureAwait(true);

			return result.Reason == ResultReason.VoicesListRetrieved
				? [.. result.Voices.Select(v => new VoiceInfo
				{
					Id = v.ShortName,
					Name = $"{v.LocalName} ({v.Locale})",
					Locale = v.Locale,
					Gender = v.Gender.ToString()
				})]
				: [];
		}

		public void Dispose() { }
	}
}
