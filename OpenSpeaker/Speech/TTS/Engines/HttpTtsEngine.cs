using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
using OpenSpeaker.Infrastructure.Logging;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal abstract class HttpTtsEngine(string clientName, string baseUrl, IAppLogger? logger = null) : ITtsEngine
	{
		[SuppressMessage("Reliability", "CA2213", Justification = "Shared client owned by HttpClientFactory.")]
		protected readonly HttpClient Http = HttpClientFactory.GetClient(clientName, baseUrl);
		protected readonly IAppLogger? Logger = logger;
		protected string ApiKey = string.Empty;

		public abstract string EngineId { get; }
		public virtual bool IsConfigured => !string.IsNullOrEmpty(ApiKey);
		public abstract IReadOnlyList<EngineParameterDef> GetParameters();

		public virtual void Configure(string configJson)
		{
			ApiKey = JObject.Parse(configJson)["apiKey"]?.Value<string>() ?? string.Empty;
		}

		protected abstract void ApplyAuth(HttpRequestMessage request);

		protected async Task<byte[]> PostJsonForBytesAsync(string path, object body, Action<HttpRequestMessage>? configureRequest = null)
		{
			HttpResponseMessage response = await SendJsonAsync(path, body, configureRequest).ConfigureAwait(true);
			byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(true);
			return !response.IsSuccessStatusCode
				? throw new HttpRequestException($"{EngineId} TTS failed ({(int)response.StatusCode}): {Encoding.UTF8.GetString(bytes)}")
				: bytes;
		}

		protected async Task<string> PostJsonForStringAsync(string path, object body, Action<HttpRequestMessage>? configureRequest = null)
		{
			HttpResponseMessage response = await SendJsonAsync(path, body, configureRequest).ConfigureAwait(true);
			string text = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
			return !response.IsSuccessStatusCode
				? throw new HttpRequestException($"{EngineId} TTS failed ({(int)response.StatusCode}): {text}")
				: text;
		}

		private async Task<HttpResponseMessage> SendJsonAsync(string path, object body, Action<HttpRequestMessage>? configureRequest = null)
		{
			using HttpRequestMessage request = new(HttpMethod.Post, path)
			{
				Content = new StringContent(JsonConvert.SerializeObject(body), Encoding.UTF8, "application/json"),
			};
			ApplyAuth(request);
			configureRequest?.Invoke(request);
			return await Http.SendAsync(request).ConfigureAwait(true);
		}

		protected async Task<JToken?> GetJsonAsync(string path, HttpClient? client = null)
		{
			using HttpRequestMessage request = new(HttpMethod.Get, path);
			ApplyAuth(request);
			HttpResponseMessage response = await (client ?? Http).SendAsync(request).ConfigureAwait(true);
			return !response.IsSuccessStatusCode ? null : JToken.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(true));
		}

		protected async Task<List<VoiceInfo>> FetchAllPagesAsync(
			Func<string?, string> urlForCursor,
			Func<JObject, JArray> selectItems,
			Func<JObject, JArray, string?, string?> nextCursor,
			Func<JToken, VoiceInfo?> mapVoice,
			HttpClient? client = null)
		{
			HttpClient http = client ?? Http;
			List<VoiceInfo> voices = [];
			string? cursor = null;
			while (true)
			{
				using HttpRequestMessage request = new(HttpMethod.Get, urlForCursor(cursor));
				ApplyAuth(request);
				HttpResponseMessage response = await http.SendAsync(request).ConfigureAwait(true);
				if (!response.IsSuccessStatusCode)
				{
					break;
				}

				JObject obj = JObject.Parse(await response.Content.ReadAsStringAsync().ConfigureAwait(true));
				JArray items = selectItems(obj);
				foreach (JToken item in items)
				{
					VoiceInfo? voice = mapVoice(item);
					if (voice != null && !string.IsNullOrEmpty(voice.Id))
					{
						voices.Add(voice);
					}
				}

				if (items.Count == 0)
				{
					break;
				}

				cursor = nextCursor(obj, items, cursor);
				if (cursor == null)
				{
					break;
				}
			}
			return voices;
		}

		public abstract Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters);
		public abstract Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync();

		public virtual void Dispose() { }
	}
}
