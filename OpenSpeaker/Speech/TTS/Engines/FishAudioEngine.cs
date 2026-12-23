using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed partial class FishAudioEngine(IAppLogger? logger = null) : HttpTtsEngine("fishaudio", "https://api.fish.audio", logger), IVoiceSearchEngine
	{
		[GeneratedRegex("@(\\S+)")]
		private static partial Regex AuthorRegex();
		[GeneratedRegex("\"([^\"]*)\"")]
		private static partial Regex QuoteRegex();

		public const string VoiceId = "fishaudio";
		public const string VoiceName = "FishAudioTTS";

		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("speed", "Speed", 0.5, 2.0, 0.05, 1.0),
			EngineParameterDef.Combo("model", "Model",
				["s3-pro", "s3-pro-free", "s2.1-pro","s2.1-pro-free", "s2-pro", "s1", "drama-3-preview"],
				"s2.1-pro-free"),
			EngineParameterDef.SearchableVoice("voice", "Voice"),
		];

		public override string EngineId => EngineIds.FishAudio;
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

			string referenceId = parameters.Str("voice", string.Empty);
			if (string.IsNullOrEmpty(referenceId))
			{
				Logger?.Warn("Fish: no voice selected for FishAudioTTS, nothing to synthesize");
				return AudioData.Empty;
			}

			double speed = parameters.Dbl("speed", 1.0);
			string model = parameters.Str("model", "s2.1-pro-free");

			byte[] bytes = await PostJsonForBytesAsync("/v1/tts", new
			{
				text,
				reference_id = referenceId,
				format = "mp3",
				prosody = new { speed },
				latency = "normal",
			}, req => req.Headers.TryAddWithoutValidation("model", model)).ConfigureAwait(true);
			return await AudioDecoder.DecodeAsync(bytes).ConfigureAwait(true);
		}

		public override Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			Logger?.Info($"Fish: returning single '{VoiceName}' pseudo-voice (configured={IsConfigured})");
			return !IsConfigured
				? Task.FromResult<IReadOnlyList<VoiceInfo>>([])
				: Task.FromResult<IReadOnlyList<VoiceInfo>>(
			[
				new VoiceInfo { Id = VoiceId, Name = VoiceName, EngineId = EngineId },
			]);
		}

		public Task<IReadOnlyList<VoiceInfo>> TopVoicesAsync(int limit)
		{
			return FetchModelsAsync($"/model?page_size={limit}&page_number=1&sort_by=task_count");
		}

		public async Task<IReadOnlyList<VoiceInfo>> SearchVoicesAsync(string query, int limit)
		{
			if (string.IsNullOrWhiteSpace(query))
			{
				return await TopVoicesAsync(limit).ConfigureAwait(true);
			}

			string text = query.Trim();
			if (text.StartsWith('#'))
			{
				string id = text[1..].Trim();
				if (id.Length == 0)
				{
					return await TopVoicesAsync(limit).ConfigureAwait(true);
				}

				VoiceInfo? voice = await ResolveVoiceAsync(id).ConfigureAwait(true);
				return voice != null ? [voice] : Array.Empty<VoiceInfo>();
			}

			string? authorId = null;
			Match authorMatch = AuthorRegex().Match(text);
			if (authorMatch.Success)
			{
				authorId = authorMatch.Groups[1].Value;
				text = text.Remove(authorMatch.Index, authorMatch.Length).Trim();
			}

			string? exactText = null;
			Match quoteMatch = QuoteRegex().Match(text);
			if (quoteMatch.Success)
			{
				exactText = quoteMatch.Groups[1].Value;
				text = text.Remove(quoteMatch.Index, quoteMatch.Length).Trim();
			}

			string titleFilter = exactText ?? text;

			string url = $"/model?page_size={limit}&page_number=1&sort_by=task_count";
			if (!string.IsNullOrEmpty(titleFilter))
			{
				url += $"&title={Uri.EscapeDataString(titleFilter)}";
			}

			if (!string.IsNullOrEmpty(authorId))
			{
				url += $"&author_id={Uri.EscapeDataString(authorId)}";
			}

			IReadOnlyList<VoiceInfo> results = await FetchModelsAsync(url).ConfigureAwait(true);

			return exactText != null
				? [.. results.Where(v => v.Name.Equals(exactText, StringComparison.OrdinalIgnoreCase))]
				: RankByRelevance(results, titleFilter);
		}

		private static IReadOnlyList<VoiceInfo> RankByRelevance(IReadOnlyList<VoiceInfo> voices, string query)
		{
			return [.. voices
				.Select((voice, index) => (voice, index))
				.OrderBy(x => MatchRank(x.voice.Name, query))
				.ThenBy(x => x.index)
				.Select(x => x.voice)];
		}

		private static int MatchRank(string name, string query)
		{
			return name.Equals(query, StringComparison.OrdinalIgnoreCase)
				? 0
				: name.StartsWith(query, StringComparison.OrdinalIgnoreCase)
				? 1
				: name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 2 : 3;
		}

		public async Task<VoiceInfo?> ResolveVoiceAsync(string id)
		{
			return string.IsNullOrEmpty(id)
				? null
				: await GetJsonAsync($"/model/{id}").ConfigureAwait(true) is not JObject obj ? null : ToVoice(obj);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task<IReadOnlyList<VoiceInfo>> FetchModelsAsync(string url)
		{
			if (!IsConfigured)
			{
				return [];
			}

			try
			{
				using HttpRequestMessage request = new(HttpMethod.Get, url);
				ApplyAuth(request);
				HttpResponseMessage response = await Http.SendAsync(request).ConfigureAwait(true);
				string body = await response.Content.ReadAsStringAsync().ConfigureAwait(true);
				if (!response.IsSuccessStatusCode)
				{
					Logger?.Warn($"Fish: voice fetch failed ({(int)response.StatusCode}): {(body.Length > 300 ? body[..300] : body)}");
					return [];
				}

				List<VoiceInfo> voices = [];
				foreach (JToken item in JObject.Parse(body)["items"] as JArray ?? [])
				{
					if (ToVoice(item) is { } voice)
					{
						voices.Add(voice);
					}
				}

				return voices;
			}
			catch (Exception ex)
			{
				Logger?.Error("Fish: voice fetch threw", ex);
				return [];
			}
		}

		private static VoiceInfo? ToVoice(JToken item)
		{
			string id = item["_id"]?.Value<string>() ?? item["id"]?.Value<string>() ?? string.Empty;
			if (string.IsNullOrEmpty(id))
			{
				return null;
			}

			string lang = (item["languages"] as JArray)?.FirstOrDefault()?.Value<string>()
					?? (item["language"] as JArray)?.FirstOrDefault()?.Value<string>()
					?? string.Empty;
			return new VoiceInfo
			{
				Id = id,
				Name = item["title"]?.Value<string>() ?? id,
				Locale = lang,
				Author = item["author"]?["nickname"]?.Value<string>() ?? string.Empty,
				LikeCount = item["like_count"]?.Value<int?>() ?? 0,
			};
		}
	}
}
