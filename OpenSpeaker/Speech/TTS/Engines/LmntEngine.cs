using System.Net.Http;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class LmntEngine(IAppLogger? logger = null) : HttpTtsEngine("lmnt", "https://api.lmnt.com", logger)
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("temperature", "Expression", 0.0, 1.0, 0.05, 0.5),
		];

		public override string EngineId => EngineIds.Lmnt;
		public override IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		protected override void ApplyAuth(HttpRequestMessage request)
		{
			_ = request.Headers.TryAddWithoutValidation("X-API-Key", ApiKey);
			_ = request.Headers.TryAddWithoutValidation("lmnt-version", "1.2");
		}

		public override async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured || string.IsNullOrWhiteSpace(text))
			{
				return AudioData.Empty;
			}

			double temperature = parameters.Dbl("temperature", 0.5);

			byte[] bytes = await PostJsonForBytesAsync("/v1/ai/speech/bytes", new
			{
				text,
				voice = voiceId,
				format = "mp3",
				temperature,
			}).ConfigureAwait(true);
			return await AudioDecoder.DecodeAsync(bytes).ConfigureAwait(true);
		}

		public override async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			return !IsConfigured
				? []
				: await GetJsonAsync("/v1/ai/voice/list").ConfigureAwait(true) is not JArray arr
				? []
				: [.. arr.Select(v => new VoiceInfo
			{
				Id = v["id"]?.Value<string>() ?? string.Empty,
				Name = v["name"]?.Value<string>() ?? string.Empty,
				Locale = v["language"]?.Value<string>() ?? string.Empty,
				Gender = v["gender"]?.Value<string>() ?? string.Empty,
			})
			.Where(v => !string.IsNullOrEmpty(v.Id))];
		}
	}
}
