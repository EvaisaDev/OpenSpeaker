using System.Net.Http;
using System.Net.Http.Headers;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class InworldEngine(IAppLogger? logger = null) : HttpTtsEngine("inworld", "https://api.inworld.ai", logger)
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("speakingRate", "Speed",   0.5, 1.5, 0.05, 1.0),
			EngineParameterDef.Combo("modelId", "Model",
				["inworld-tts-2", "inworld-tts-1.5-max", "inworld-tts-1.5-mini"],
				"inworld-tts-2"),
			EngineParameterDef.Combo("deliveryMode", "Delivery",
				["STABLE", "BALANCED", "CREATIVE"],
				"BALANCED"),
		];

		public override string EngineId => EngineIds.Inworld;
		public override IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		protected override void ApplyAuth(HttpRequestMessage request)
		{
			request.Headers.Authorization = new AuthenticationHeaderValue("Basic", ApiKey);
		}

		public override async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured || string.IsNullOrWhiteSpace(text))
			{
				return AudioData.Empty;
			}

			double speakingRate = parameters.Dbl("speakingRate", 1.0);
			string modelId = parameters.Str("modelId", "inworld-tts-2");
			string deliveryMode = parameters.Str("deliveryMode", "BALANCED");

			string respText = await PostJsonForStringAsync("/tts/v1/voice", new
			{
				text,
				voiceId,
				modelId,
				deliveryMode,
				audioConfig = new
				{
					encoding = "MP3",
					sampleRateHertz = 44100,
					speakingRate,
				},
			}).ConfigureAwait(true);

			string b64 = JObject.Parse(respText)["audioContent"]?.Value<string>()
				?? throw new InvalidOperationException($"Inworld TTS: no audioContent in response: {respText}");

			return await AudioDecoder.DecodeAsync(Convert.FromBase64String(b64)).ConfigureAwait(true);
		}

		public override async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured)
			{
				return [];
			}

			if (await GetJsonAsync("/tts/v1/voices").ConfigureAwait(true) is not JToken root)
			{
				return [];
			}

			JArray arr = root["voices"] as JArray ?? root as JArray ?? [];

			return [.. arr.Select(v => new VoiceInfo
			{
				Id = v["voiceId"]?.Value<string>() ?? string.Empty,
				Name = v["displayName"]?.Value<string>() ?? string.Empty,
				Locale = (v["languages"] as JArray)?.FirstOrDefault()?.Value<string>() ?? string.Empty,
			})
			.Where(v => !string.IsNullOrEmpty(v.Id))];
		}
	}
}
