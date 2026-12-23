using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class CustomApiEngine(CustomApiDefinition def) : ITtsEngine
	{
		private readonly CustomApiDefinition _def = def;
		private readonly HttpClient _http = new();

		public string EngineId => _def.EngineId;
		public bool IsConfigured => !string.IsNullOrWhiteSpace(_def.SynthUrl);

		public void Configure(string configJson) { }

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return [];
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		[SuppressMessage("Globalization", "CA1308", Justification = "Response formats are matched against lowercase literals.")]
		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured)
			{
				return AudioData.Empty;
			}

			try
			{
				string url = _def.SynthUrl
					.Replace("{text}", Uri.EscapeDataString(text), StringComparison.Ordinal)
					.Replace("{voice}", Uri.EscapeDataString(voiceId), StringComparison.Ordinal);

				HttpMethod method = _def.SynthMethod.Equals("GET", StringComparison.OrdinalIgnoreCase) ? HttpMethod.Get : HttpMethod.Post;
				using HttpRequestMessage request = new(method, url);

				foreach (ApiHeader h in _def.SynthHeaders)
				{
					if (!string.IsNullOrEmpty(h.Key))
					{
						_ = request.Headers.TryAddWithoutValidation(h.Key, h.Value);
					}
				}

				if (method == HttpMethod.Post && !string.IsNullOrEmpty(_def.SynthBodyTemplate))
				{
					string body = _def.SynthBodyTemplate
						.Replace("{text}", JsonEscape(text), StringComparison.Ordinal)
						.Replace("{voice}", JsonEscape(voiceId), StringComparison.Ordinal);
					request.Content = new StringContent(body, Encoding.UTF8, "application/json");
				}

				HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
				if (!response.IsSuccessStatusCode)
				{
					return AudioData.Empty;
				}

				byte[] audioBytes;
				switch (_def.ResponseFormat.ToLowerInvariant())
				{
					case "base64":
						string jsonB64 = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
						JToken? b64Token = Select(JToken.Parse(jsonB64), _def.ResponseAudioPath);
						audioBytes = Convert.FromBase64String(b64Token?.Value<string>() ?? "");
						break;
					case "url":
						string jsonUrl = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
						JToken? urlToken = Select(JToken.Parse(jsonUrl), _def.ResponseAudioPath);
						audioBytes = await _http.GetByteArrayAsync(new Uri(urlToken?.Value<string>() ?? "", UriKind.RelativeOrAbsolute)).ConfigureAwait(true);
						break;
					default:
						audioBytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
						break;
				}

				return await AudioDecoder.DecodeAsync(audioBytes, _def.AudioFormat).ConfigureAwait(true);
			}
			catch { return AudioData.Empty; }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			if (string.IsNullOrWhiteSpace(_def.VoicesUrl))
			{
				return [];
			}

			try
			{
				HttpMethod method = _def.VoicesMethod.Equals("POST", StringComparison.OrdinalIgnoreCase) ? HttpMethod.Post : HttpMethod.Get;
				using HttpRequestMessage request = new(method, _def.VoicesUrl);
				foreach (ApiHeader h in _def.VoicesHeaders)
				{
					if (!string.IsNullOrEmpty(h.Key))
					{
						_ = request.Headers.TryAddWithoutValidation(h.Key, h.Value);
					}
				}

				HttpResponseMessage response = await _http.SendAsync(request).ConfigureAwait(true);
				if (!response.IsSuccessStatusCode)
				{
					return [];
				}

				string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
				JToken root = JToken.Parse(json);

				IEnumerable<JToken> items;
				if (string.IsNullOrEmpty(_def.VoicesArrayPath))
				{
					items = root as JArray ?? new JArray(root);
				}
				else
				{
					IEnumerable<JToken> selected = root.SelectTokens(_def.VoicesArrayPath);
					items = selected.SelectMany(t => t is JArray a ? a.AsEnumerable() : [t]);
				}

				return [.. items
					.Select(v => new VoiceInfo
					{
						Id = Select(v, _def.VoiceIdField)?.Value<string>() ?? string.Empty,
						Name = Select(v, _def.VoiceNameField)?.Value<string>() ?? string.Empty
					})
					.Where(v => !string.IsNullOrEmpty(v.Id))];
			}
			catch { return []; }
		}

		private static JToken? Select(JToken root, string? path)
		{
			return string.IsNullOrEmpty(path) ? root : root.SelectToken(path);
		}

		private static string JsonEscape(string s)
		{
			return s.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal).Replace("\n", "\\n", StringComparison.Ordinal).Replace("\r", "\\r", StringComparison.Ordinal).Replace("\t", "\\t", StringComparison.Ordinal);
		}

		public void Dispose()
		{
			_http.Dispose();
		}
	}
}
