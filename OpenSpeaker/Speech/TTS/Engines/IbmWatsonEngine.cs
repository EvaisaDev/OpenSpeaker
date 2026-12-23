using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class IbmWatsonEngine : ITtsEngine
	{
		private string _apiKey = string.Empty;
		private string _serviceUrl = string.Empty;
		[SuppressMessage("Reliability", "CA2213", Justification = "Shared client owned by HttpClientFactory.")]
		private readonly HttpClient _http = HttpClientFactory.GetClient("ibmwatson");

		public string EngineId => EngineIds.IbmWatson;
		public bool IsConfigured => !string.IsNullOrEmpty(_apiKey) && !string.IsNullOrEmpty(_serviceUrl);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return [];
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			string envPath = obj["envFilePath"]?.Value<string>() ?? string.Empty;
			if (!string.IsNullOrEmpty(envPath) && File.Exists(envPath))
			{
				Dictionary<string, string> env = File.ReadAllLines(envPath)
					.Where(l => l.Contains('=', StringComparison.Ordinal) && !l.TrimStart().StartsWith('#'))
					.Select(l => l.Split('=', 2))
					.ToDictionary(p => p[0].Trim(), p => p[1].Trim());
				_ = env.TryGetValue("TEXT_TO_SPEECH_APIKEY", out _apiKey!);
				if (string.IsNullOrEmpty(_apiKey))
				{
					_ = env.TryGetValue("TEXT_TO_SPEECH_IAM_APIKEY", out _apiKey!);
				}

				_ = env.TryGetValue("TEXT_TO_SPEECH_URL", out _serviceUrl!);
				_apiKey ??= string.Empty;
				_serviceUrl ??= string.Empty;
			}
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured)
			{
				return AudioData.Empty;
			}

			string credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"apikey:{_apiKey}"));
			using HttpRequestMessage request = new(HttpMethod.Post, $"{_serviceUrl}/v1/synthesize?voice={Uri.EscapeDataString(voiceId)}");
			request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);
			request.Headers.Add("Accept", "audio/mp3");
			request.Content = new StringContent(JsonConvert.SerializeObject(new { text }), Encoding.UTF8, "application/json");

			HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
			byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
			return !response.IsSuccessStatusCode
				? throw new HttpRequestException($"IBM Watson synthesize failed ({(int)response.StatusCode}): {Encoding.UTF8.GetString(bytes)}")
				: await AudioDecoder.DecodeAsync(bytes).ConfigureAwait(true);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (!IsConfigured)
			{
				return [];
			}

			string credentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"apikey:{_apiKey}"));
			using HttpRequestMessage request = new(HttpMethod.Get, $"{_serviceUrl}/v1/voices");
			request.Headers.Authorization = new AuthenticationHeaderValue("Basic", credentials);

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
					Id = v["name"]!.Value<string>() ?? string.Empty,
					Name = v["name"]!.Value<string>() ?? string.Empty,
					Locale = v["language"]?.Value<string>() ?? string.Empty,
					Gender = v["gender"]?.Value<string>() ?? string.Empty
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
