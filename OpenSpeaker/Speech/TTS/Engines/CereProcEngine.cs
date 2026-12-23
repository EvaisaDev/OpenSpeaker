using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class CereProcEngine : ITtsEngine
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("speed", "Speed", -20, 20, 1, 0.0),
			EngineParameterDef.Slider("pitch", "Pitch", -20, 20, 1, 1.0)
		];

		private string _username = string.Empty;
		private string _password = string.Empty;
		private string _token = string.Empty;
		[SuppressMessage("Reliability", "CA2213", Justification = "Shared client owned by HttpClientFactory.")]
		private readonly HttpClient _http = HttpClientFactory.GetClient("cereproc", "https://api.cerevoice.com");
		private readonly SemaphoreSlim _tokenLock = new(1, 1);

		public string EngineId => EngineIds.CereProc;
		public bool IsConfigured => !string.IsNullOrEmpty(_username) && !string.IsNullOrEmpty(_password);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_username = obj["username"]?.Value<string>() ?? string.Empty;
			_password = obj["password"]?.Value<string>() ?? string.Empty;
			_token = string.Empty;
		}

		private async Task<string> GetTokenAsync()
		{
			string cached = _token;
			if (!string.IsNullOrEmpty(cached))
			{
				return cached;
			}

			await _tokenLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (string.IsNullOrEmpty(_token))
				{
					_token = await FetchTokenAsync().ConfigureAwait(true);
				}

				return _token;
			}
			finally { _ = _tokenLock.Release(); }
		}

		private async Task<string> RefreshTokenAsync(string staleToken)
		{
			await _tokenLock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (_token == staleToken || string.IsNullOrEmpty(_token))
				{
					_token = await FetchTokenAsync().ConfigureAwait(true);
				}

				return _token;
			}
			finally { _ = _tokenLock.Release(); }
		}

		private async Task<string> FetchTokenAsync()
		{
			string credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{_username}:{_password}"));
			using HttpRequestMessage request = new(HttpMethod.Get, "/v2/auth");
			request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

			HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
			string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
			if (!response.IsSuccessStatusCode)
			{
				throw new HttpRequestException($"CereProc auth failed ({(int)response.StatusCode}): {json}");
			}

			string token = JObject.Parse(json)["access_token"]?.Value<string>() ?? string.Empty;
			return string.IsNullOrEmpty(token) ? throw new HttpRequestException($"CereProc auth: no access_token in response: {json}") : token;
		}

		private async Task<HttpResponseMessage> SendAuthedAsync(Func<HttpRequestMessage> buildRequest)
		{
			string token = await GetTokenAsync().ConfigureAwait(true);
			HttpRequestMessage request = buildRequest();
			request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
			HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
			if (response.StatusCode == System.Net.HttpStatusCode.Unauthorized)
			{
				token = await RefreshTokenAsync(token).ConfigureAwait(true);
				request = buildRequest();
				request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
				response = await _http.SendAsync(request).ConfigureAwait(true);
			}
			return response;
		}

		private Task<HttpResponseMessage> AuthedGetAsync(string url)
		{
			return SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Get, url));
		}

		private Task<HttpResponseMessage> AuthedPostAsync(string url, HttpContent content)
		{
			return SendAuthedAsync(() => new HttpRequestMessage(HttpMethod.Post, url) { Content = content });
		}

		private static string BuildSsml(string text, SynthParams parameters)
		{
			double speed = parameters.Dbl("speed", 0.0);
			double pitch = parameters.Dbl("pitch", 1.0);
			double ratePct = Math.Clamp(100.0 + (speed * 5.0), 20.0, 200.0);
			double pitchPct = Math.Clamp((pitch - 1.0) * 5.0, -100.0, 100.0);
			string rateStr = $"{ratePct:F0}%";
			string pitchStr = pitchPct >= 0 ? $"+{pitchPct:F0}%" : $"{pitchPct:F0}%";
			string inner = $"""<prosody rate="{rateStr}" pitch="{pitchStr}">{System.Security.SecurityElement.Escape(text)}</prosody>""";
			return $"""<speak xmlns="http://www.w3.org/2001/10/synthesis">{inner}</speak>""";
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured)
			{
				return AudioData.Empty;
			}

			string ssml = BuildSsml(text, parameters);
			StringContent content = new(ssml, Encoding.UTF8, "application/xml");
			HttpResponseMessage response = await AuthedPostAsync($"/v2/speak?voice={Uri.EscapeDataString(voiceId)}&audio_format=mp3", content).ConfigureAwait(true);

			byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
			return !response.IsSuccessStatusCode
				? throw new HttpRequestException($"CereProc speak failed ({(int)response.StatusCode}): {Encoding.UTF8.GetString(bytes)}")
				: await AudioDecoder.DecodeAsync(bytes).ConfigureAwait(true);
		}

		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured)
			{
				return [];
			}

			HttpResponseMessage response = await AuthedGetAsync("/v2/voices").ConfigureAwait(true);
			string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
			if (!response.IsSuccessStatusCode)
			{
				throw new HttpRequestException($"CereProc voices failed ({(int)response.StatusCode}): {json}");
			}

			JObject obj = JObject.Parse(json);
			JArray arr = obj["voices"] as JArray ?? JArray.Parse(json);
			return [.. arr.Select(v => new VoiceInfo
			{
				Id = v["name"]?.Value<string>() ?? string.Empty,
				Name = v["name"]?.Value<string>() ?? string.Empty,
				Locale = $"{v["language_iso"]?.Value<string>() ?? "en"}-{v["country_iso"]?.Value<string>() ?? "GB"}",
				Gender = v["gender"]?.Value<string>() ?? string.Empty
			}).Where(v => !string.IsNullOrEmpty(v.Id))];
		}

		public void Dispose()
		{
			_tokenLock.Dispose();
		}
	}
}
