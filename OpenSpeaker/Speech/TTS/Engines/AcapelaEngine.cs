using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed class AcapelaEngine : ITtsEngine
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("rate", "Rate", 60, 240, 10, 100),
			EngineParameterDef.Slider("pitch", "Pitch", 0, 200, 10, 100)
		];

		private string _account = string.Empty;
		private string _password = string.Empty;
		private string _appName = string.Empty;
		[SuppressMessage("Reliability", "CA2213", Justification = "Shared client owned by HttpClientFactory.")]
		private readonly HttpClient _http = HttpClientFactory.GetClient("acapela", "https://vaas.acapela-cloud.com");

		public string EngineId => EngineIds.Acapela;
		public bool IsConfigured => !string.IsNullOrEmpty(_account) && !string.IsNullOrEmpty(_password);

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		public void Configure(string configJson)
		{
			JObject obj = JObject.Parse(configJson);
			_account = obj["account"]?.Value<string>() ?? string.Empty;
			_password = obj["password"]?.Value<string>() ?? string.Empty;
			_appName = obj["applicationName"]?.Value<string>() ?? "OpenSpeaker";
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			if (!IsConfigured)
			{
				return AudioData.Empty;
			}

			Dictionary<string, string> formData = new()
			{
				["req_loginID"] = _account,
				["req_passwd"] = _password,
				["req_vers"] = "2",
				["req_snd_id"] = _appName,
				["req_voice"] = voiceId,
				["req_text"] = text,
				["req_spd"] = parameters.Int("rate", 100).ToString(CultureInfo.CurrentCulture),
				["req_vct"] = parameters.Int("pitch", 100).ToString(CultureInfo.CurrentCulture),
				["req_vol"] = "100",
				["req_snd_type"] = "MP3"
			};

			using FormUrlEncodedContent content = new(formData);
			HttpResponseMessage response = await _http.PostAsync(new Uri("/Services/Synthesizer", UriKind.Relative), content).ConfigureAwait(true);
			if (!response.IsSuccessStatusCode)
			{
				throw new HttpRequestException($"Acapela TTS failed ({(int)response.StatusCode})");
			}

			string json = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
			JObject obj2 = JObject.Parse(json);
			string sndUrl = obj2["snd_url"]?.Value<string>() ?? string.Empty;
			if (string.IsNullOrEmpty(sndUrl))
			{
				throw new InvalidOperationException($"Acapela TTS: no snd_url in response: {json}");
			}

			byte[] mp3Bytes = await _http.GetByteArrayAsync(new Uri(sndUrl, UriKind.RelativeOrAbsolute)).ConfigureAwait(true);
			return await AudioDecoder.DecodeAsync(mp3Bytes).ConfigureAwait(true);
		}

		public Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			return Task.FromResult<IReadOnlyList<VoiceInfo>>([]);
		}

		public void Dispose() { }
	}
}
