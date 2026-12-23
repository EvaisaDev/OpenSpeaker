using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed partial class ElevenLabsEngine : ITtsEngine
	{
		private static readonly IReadOnlyList<string> FallbackModelOptions =
		[
			"eleven_multilingual_v2", "eleven_turbo_v2_5", "eleven_flash_v2_5",
			"eleven_v3", "eleven_monolingual_v1"
		];

		private IReadOnlyList<string> _modelOptions = FallbackModelOptions;
		private IReadOnlyList<EngineParameterDef>? _schema;

		private string _apiKey = string.Empty;
		[SuppressMessage("Reliability", "CA2213", Justification = "Shared client owned by HttpClientFactory.")]
		private readonly HttpClient _http = HttpClientFactory.GetClient("elevenlabs", "https://api.elevenlabs.io");

		public string EngineId => EngineIds.ElevenLabs;
		public bool IsConfigured => !string.IsNullOrEmpty(_apiKey);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return _schema ??= BuildSchema();
		}

		private IReadOnlyList<EngineParameterDef> BuildSchema()
		{
			return
		[
			EngineParameterDef.Slider("stability", "Stability", 0, 1, 0.01, 0.5),
			EngineParameterDef.Slider("similarity_boost", "Similarity", 0, 1, 0.01, 0.75),
			EngineParameterDef.Slider("style", "Style", 0, 1, 0.01, 0),
			EngineParameterDef.Combo("model", "Model", _modelOptions, _modelOptions[0])
		];
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_apiKey = obj["apiKey"]?.Value<string>() ?? string.Empty;
			_schema = null;
			if (IsConfigured)
			{
				_ = RefreshModelsAsync();
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task RefreshModelsAsync()
		{
			try
			{
				using HttpRequestMessage request = new(HttpMethod.Get, "/v1/models");
				request.Headers.Add("xi-api-key", _apiKey);
				HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
				if (!response.IsSuccessStatusCode)
				{
					return;
				}

				string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
				JArray arr = JArray.Parse(json);
				List<string> ids = [.. arr
					.Where(m => m["can_do_text_to_speech"]?.Value<bool>() == true)
					.Select(m => m["model_id"]?.Value<string>() ?? string.Empty)
					.Where(id => !string.IsNullOrEmpty(id))];
				if (ids.Count > 0)
				{
					_modelOptions = ids;
					_schema = null;
				}
			}
			catch { }
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured)
			{
				return AudioData.Empty;
			}

			if (!HasSpeakableText(text))
			{
				return AudioData.Empty;
			}

			var body = new
			{
				text,
				model_id = parameters.Str("model", "eleven_multilingual_v2"),
				voice_settings = new
				{
					stability = parameters.Dbl("stability", 0.5),
					similarity_boost = parameters.Dbl("similarity_boost", 0.75),
					style = parameters.Dbl("style", 0)
				}
			};

			using HttpRequestMessage request = new(HttpMethod.Post, $"/v1/text-to-speech/{voiceId}")
			{
				Content = new StringContent(JsonConvert.SerializeObject(body), System.Text.Encoding.UTF8, "application/json")
			};
			request.Headers.Add("xi-api-key", _apiKey);
			request.Headers.Add("Accept", "audio/mpeg");

			HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
			if (!response.IsSuccessStatusCode)
			{
				string err = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
				throw new HttpRequestException($"ElevenLabs synthesis failed ({(int)response.StatusCode}): {err}");
			}

			byte[] mp3Bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
			return await AudioDecoder.DecodeAsync(mp3Bytes).ConfigureAwait(true);
		}

		[System.Text.RegularExpressions.GeneratedRegex(@"\[[^\]]*\]")]
		private static partial System.Text.RegularExpressions.Regex AudioTagRegex();

		private static bool HasSpeakableText(string text)
		{
			if (string.IsNullOrWhiteSpace(text))
			{
				return false;
			}

			string stripped = AudioTagRegex().Replace(text, string.Empty);
			return stripped.Any(c => char.IsLetterOrDigit(c) || char.IsPunctuation(c));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured)
			{
				return [];
			}

			using HttpRequestMessage request = new(HttpMethod.Get, "/v1/voices");
			request.Headers.Add("xi-api-key", _apiKey);

			try
			{
				HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
				if (!response.IsSuccessStatusCode)
				{
					return [];
				}

				string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
				JObject obj = JObject.Parse(json);
				return [.. obj["voices"]!.Select(v => new VoiceInfo
				{
					Id = v["voice_id"]!.Value<string>() ?? string.Empty,
					Name = v["name"]!.Value<string>() ?? string.Empty,
					Locale = "en-US",
					Gender = "Neutral"
				})];
			}
			catch
			{
				return [];
			}
		}

		public void Dispose() { }
	}
}
