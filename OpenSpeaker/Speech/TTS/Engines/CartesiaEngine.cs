using System.Net.Http;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class CartesiaEngine(IAppLogger? logger = null) : HttpTtsEngine("cartesia", "https://api.cartesia.ai", logger)
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("speed",  "Speed",  -1.0, 1.0, 0.05, 0.0),
			EngineParameterDef.Combo("model", "Model",
				["sonic-3.5", "sonic-3", "sonic-latest"],
				"sonic-3.5"),
		];

		public override string EngineId => EngineIds.Cartesia;
		public override IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		protected override void ApplyAuth(HttpRequestMessage request)
		{
			_ = request.Headers.TryAddWithoutValidation("X-API-Key", ApiKey);
			_ = request.Headers.TryAddWithoutValidation("Cartesia-Version", "2026-03-01");
		}

		public override async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured || string.IsNullOrWhiteSpace(text))
			{
				return AudioData.Empty;
			}

			double speed = parameters.Dbl("speed", 0.0);
			string modelId = parameters.Str("model", "sonic-3.5");

			byte[] bytes = await PostJsonForBytesAsync("/tts/bytes", new
			{
				model_id = modelId,
				transcript = text,
				voice = new { mode = "id", id = voiceId },
				output_format = new
				{
					container = "mp3",
					bit_rate = 128000,
					sample_rate = 44100,
				},
				generation_config = new { speed },
			}).ConfigureAwait(true);
			return await AudioDecoder.DecodeAsync(bytes).ConfigureAwait(true);
		}

		public override async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			return !IsConfigured
				? []
				: (IReadOnlyList<VoiceInfo>)await FetchAllPagesAsync(
				cursor => cursor == null ? "/voices?limit=100" : $"/voices?limit=100&starting_after={cursor}",
				obj => obj["data"] as JArray ?? [],
				(obj, items, cursor) => (obj["has_more"]?.Value<bool?>() ?? false)
					? items.Last()["id"]?.Value<string>()
					: null,
				v =>
				{
					string id = v["id"]?.Value<string>() ?? string.Empty;
					return string.IsNullOrEmpty(id)
						? null
						: new VoiceInfo
						{
							Id = id,
							Name = v["name"]?.Value<string>() ?? id,
							Locale = v["language"]?.Value<string>() ?? string.Empty,
							Gender = v["gender"]?.Value<string>() ?? string.Empty,
						};
				}).ConfigureAwait(true);
		}
	}
}
