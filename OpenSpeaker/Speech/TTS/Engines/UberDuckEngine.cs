using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class UberDuckEngine : ITtsEngine
	{
		private string _apiKey = string.Empty;
		[SuppressMessage("Reliability", "CA2213", Justification = "Shared client owned by HttpClientFactory.")]
		private readonly HttpClient _http = HttpClientFactory.GetClient("uberduck", "https://api.uberduck.ai");

		public string EngineId => EngineIds.UberDuck;
		public bool IsConfigured => !string.IsNullOrEmpty(_apiKey);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return [];
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_apiKey = obj["apiKey"]?.Value<string>() ?? string.Empty;
		}

		private void SetAuth(HttpRequestMessage request)
		{
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _apiKey);
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured)
			{
				return AudioData.Empty;
			}

			using HttpRequestMessage request = new(HttpMethod.Post, "/v1/text-to-speech")
			{
				Content = new StringContent(
					JsonConvert.SerializeObject(new { text, voice = voiceId }),
					Encoding.UTF8, "application/json")
			};
			SetAuth(request);

			HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
			if (!response.IsSuccessStatusCode)
			{
				throw new HttpRequestException($"Uberduck TTS failed ({(int)response.StatusCode})");
			}

			string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
			string? audioUrl = JObject.Parse(json)["audio_url"]?.Value<string>();
			if (string.IsNullOrEmpty(audioUrl))
			{
				throw new InvalidOperationException($"Uberduck TTS: no audio_url in response: {json}");
			}

			byte[] audioBytes = await _http.GetByteArrayAsync(new Uri(audioUrl, UriKind.RelativeOrAbsolute)).ConfigureAwait(true);
			return await AudioDecoder.DecodeAsync(audioBytes).ConfigureAwait(true);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured)
			{
				return [];
			}

			using HttpRequestMessage request = new(HttpMethod.Get, "/v1/voices");
			SetAuth(request);

			try
			{
				HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
				if (!response.IsSuccessStatusCode)
				{
					return [];
				}

				string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
				JArray arr = JArray.Parse(json);
				return [.. arr.Select(v => new VoiceInfo
				{
					Id = v["uuid"]?.Value<string>() ?? v["name"]?.Value<string>() ?? string.Empty,
					Name = v["display_name"]?.Value<string>() ?? v["name"]?.Value<string>() ?? string.Empty,
					Locale = v["language"]?.Value<string>() ?? "en-US",
					Gender = v["gender"]?.Value<string>() ?? "Neutral"
				}).Where(v => !string.IsNullOrEmpty(v.Id))];
			}
			catch
			{
				return [];
			}
		}

		public void Dispose() { }
	}
}
