using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class TtsMonsterEngine : ITtsEngine
	{
		private static readonly HttpClient _wutface = HttpClientFactory.GetClient("ttsmonster-wutface", "https://wutface.tts.monster/");
		private static readonly HttpClient _gcf = HttpClientFactory.GetClient("ttsmonster-gcf", "https://us-central1-tts-monster.cloudfunctions.net/");
		private static readonly HttpClient _official = HttpClientFactory.GetClient("ttsmonster-api", "https://api.console.tts.monster");
		private static readonly HttpClient _download = HttpClientFactory.GetClient("ttsmonster-dl");

		private string _userId = string.Empty;
		private string _apiKey = string.Empty;
		private string _apiToken = string.Empty;

		private bool UseOverlay => !string.IsNullOrEmpty(_userId) && !string.IsNullOrEmpty(_apiKey);

		public string EngineId => EngineIds.TtsMonster;
		public bool IsConfigured => UseOverlay || !string.IsNullOrEmpty(_apiToken);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return [];
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_apiToken = obj["apiToken"]?.Value<string>()?.Trim() ?? string.Empty;

			string overlayUrl = obj["overlayUrl"]?.Value<string>()?.Trim() ?? string.Empty;
			_userId = string.Empty;
			_apiKey = string.Empty;
			if (!string.IsNullOrEmpty(overlayUrl))
			{
				ParseOverlayUrl(overlayUrl);
			}
		}

		private void ParseOverlayUrl(string input)
		{
			string trimmed = input.TrimEnd('/');
			if (Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? uri))
			{
				string[] parts = uri.AbsolutePath.Trim('/').Split('/');
				if (parts.Length >= 2) { _userId = parts[^2]; _apiKey = parts[^1]; return; }
			}
			string[] segs = trimmed.Split('/');
			if (segs.Length >= 2) { _userId = segs[^2]; _apiKey = segs[^1]; }
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			return !IsConfigured
				? throw new InvalidOperationException("TTS.Monster is not configured. Paste your overlay URL or API token in engine settings.")
				: UseOverlay
				? await SynthesizeOverlay(text, voiceId).ConfigureAwait(true)
				: await SynthesizeOfficial(text, voiceId).ConfigureAwait(true);
		}

		private async Task<AudioData> SynthesizeOverlay(string text, string voiceId)
		{
			var payload = new
			{
				data = new
				{
					userId = _userId,
					key = _apiKey,
					ai = true,
					message = $"{voiceId}: {text}",
					details = new { provider = "OpenSpeaker" }
				}
			};

			using HttpRequestMessage req = new(HttpMethod.Post, "generateTTS")
			{
				Content = new StringContent(JsonConvert.SerializeObject(payload), Encoding.UTF8, "application/json")
			};
			HttpResponseMessage resp = await _gcf.SendAsync(req).ConfigureAwait(true);
			string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
			if (!resp.IsSuccessStatusCode)
			{
				throw new HttpRequestException($"generateTTS failed ({(int)resp.StatusCode}): {json}");
			}

			string link = JObject.Parse(json)["data"]?["link"]?.Value<string>() ?? string.Empty;
			return string.IsNullOrEmpty(link)
				? throw new InvalidOperationException($"No audio link in response: {json}")
				: await DownloadWav(link).ConfigureAwait(true);
		}

		private async Task<AudioData> SynthesizeOfficial(string text, string voiceId)
		{
			var body = new { voice_id = voiceId, message = text, return_usage = false };
			using HttpRequestMessage req = new(HttpMethod.Post, "/generate")
			{
				Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json")
			};
			req.Headers.Add("Authorization", _apiToken);

			HttpResponseMessage resp = await _official.SendAsync(req).ConfigureAwait(true);
			string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
			if (!resp.IsSuccessStatusCode)
			{
				throw new HttpRequestException($"generate failed ({(int)resp.StatusCode}): {json}");
			}

			string audioUrl = JObject.Parse(json)["url"]?.Value<string>() ?? string.Empty;
			return string.IsNullOrEmpty(audioUrl)
				? throw new InvalidOperationException($"No url in response: {json}")
				: await DownloadWav(audioUrl).ConfigureAwait(true);
		}

		private static async Task<AudioData> DownloadWav(string url)
		{
			byte[] audioBytes = await _download.GetByteArrayAsync(new Uri(url, UriKind.RelativeOrAbsolute)).ConfigureAwait(true);
			return await AudioDecoder.DecodeAsync(audioBytes, "wav").ConfigureAwait(true);
		}

		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			return !IsConfigured
				? []
				: (IReadOnlyList<VoiceInfo>)(UseOverlay ? await GetVoicesOverlay().ConfigureAwait(true) : await GetVoicesOfficial().ConfigureAwait(true));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<List<VoiceInfo>> GetVoicesOverlay()
		{
			try
			{
				List<VoiceInfo> voices = [];

				var body = new { userId = _userId, apiKey = _apiKey };
				using HttpRequestMessage req = new(HttpMethod.Post, "")
				{
					Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json")
				};
				HttpResponseMessage resp = await _wutface.SendAsync(req).ConfigureAwait(true);
				JToken? msg = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(true))["message"];

				foreach (JToken v in msg?["voices"] as JArray ?? [])
				{
					string name = v.Value<string>() ?? string.Empty;
					if (!string.IsNullOrEmpty(name))
					{
						voices.Add(new VoiceInfo { Id = name, Name = Capitalize(name), Locale = "en-US", Gender = "Neutral" });
					}
				}

				foreach (JToken v in msg?["customVoices"] as JArray ?? [])
				{
					string name = (v is JObject vo ? vo["name"]?.Value<string>() : v.Value<string>()) ?? string.Empty;
					if (!string.IsNullOrEmpty(name) && !voices.Any(x => x.Id == name))
					{
						voices.Add(new VoiceInfo { Id = name, Name = $"{Capitalize(name)} (Custom)", Locale = "en-US", Gender = "Neutral" });
					}
				}

				try
				{
					HttpResponseMessage upResp = await _gcf.GetAsync(new Uri("getUltraPremiumVoices", UriKind.Relative)).ConfigureAwait(true);
					JObject upJson = JObject.Parse(await upResp.Content.ReadAsStringAsync().ConfigureAwait(true));
					foreach (JToken v in upJson["ultraPremiumVoices"] as JArray ?? [])
					{
						string name = v.Value<string>() ?? string.Empty;
						if (!string.IsNullOrEmpty(name) && !voices.Any(x => x.Id == name))
						{
							voices.Add(new VoiceInfo { Id = name, Name = $"{Capitalize(name)} (Ultra Premium)", Locale = "en-US", Gender = "Neutral" });
						}
					}
				}
				catch { }

				return voices;
			}
			catch { return []; }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<List<VoiceInfo>> GetVoicesOfficial()
		{
			try
			{
				using HttpRequestMessage req = new(HttpMethod.Post, "/voices");
				req.Headers.Add("Authorization", _apiToken);

				HttpResponseMessage resp = await _official.SendAsync(req).ConfigureAwait(true);
				if (!resp.IsSuccessStatusCode)
				{
					return [];
				}

				JObject obj = JObject.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(true));
				List<VoiceInfo> voices = [];

				void AddVoices(JToken? arr, bool custom)
				{
					if (arr is not JArray a)
					{
						return;
					}

					foreach (JToken v in a)
					{
						string id = v["voice_id"]?.Value<string>() ?? string.Empty;
						string name = v["name"]?.Value<string>() ?? string.Empty;
						if (string.IsNullOrEmpty(id))
						{
							continue;
						}

						voices.Add(new VoiceInfo
						{
							Id = id,
							Name = custom ? $"{name} (Custom)" : name,
							Locale = v["metadata"]?.Value<string>()?.Split('|').FirstOrDefault() ?? "en-US",
							Gender = v["metadata"]?.Value<string>()?.Split('|').ElementAtOrDefault(1) ?? "Neutral",
						});
					}
				}

				AddVoices(obj["voices"], false);
				AddVoices(obj["customVoices"], true);
				return voices;
			}
			catch { return []; }
		}

		private static string Capitalize(string s)
		{
			return string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], CultureInfo.CurrentCulture) + s[1..];
		}

		public void Dispose() { }
	}
}
