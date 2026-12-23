using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http;
using System.Net.Http.Headers;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class ResembleEngine(IAppLogger? logger = null) : HttpTtsEngine("resemble", "https://f.cluster.resemble.ai", logger)
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Combo("model", "Model",
				["auto", "chatterbox-turbo", "chatterbox", "chatterbox-multilingual"],
				"auto"),
		];

		[SuppressMessage("Reliability", "CA2213", Justification = "Shared client owned by HttpClientFactory.")]
		private readonly HttpClient _apiHttp = HttpClientFactory.GetClient("resemble-app", "https://app.resemble.ai");

		public override string EngineId => EngineIds.Resemble;
		public override IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		protected override void ApplyAuth(HttpRequestMessage request)
		{
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", ApiKey);
		}

		public override async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured || string.IsNullOrWhiteSpace(text))
			{
				return AudioData.Empty;
			}

			string model = parameters.Str("model", "auto");

			object body = string.Equals(model, "auto", StringComparison.OrdinalIgnoreCase)
				? new { voice_uuid = voiceId, data = text, output_format = "mp3" }
				: new { voice_uuid = voiceId, data = text, model, output_format = "mp3" };

			string respText = await PostJsonForStringAsync("/synthesize", body).ConfigureAwait(true);

			string b64 = JObject.Parse(respText)["audio_content"]?.Value<string>()
				?? throw new InvalidOperationException($"Resemble TTS: no audio_content in response: {respText}");

			return await AudioDecoder.DecodeAsync(Convert.FromBase64String(b64)).ConfigureAwait(true);
		}

		public override async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			return !IsConfigured
				? []
				: (IReadOnlyList<VoiceInfo>)await FetchAllPagesAsync(
				cursor => $"/api/v2/voices?page={cursor ?? "1"}&page_size=100",
				obj => obj["items"] as JArray ?? [],
				(obj, items, cursor) =>
				{
					int page = cursor == null ? 1 : int.Parse(cursor, CultureInfo.CurrentCulture);
					return page < (obj["num_pages"]?.Value<int?>() ?? 1) ? (page + 1).ToString(CultureInfo.CurrentCulture) : null;
				},
				v =>
				{
					string id = v["uuid"]?.Value<string>() ?? string.Empty;
					return string.IsNullOrEmpty(id) ? null : new VoiceInfo { Id = id, Name = v["name"]?.Value<string>() ?? id };
				},
				client: _apiHttp).ConfigureAwait(true);
		}
	}
}
