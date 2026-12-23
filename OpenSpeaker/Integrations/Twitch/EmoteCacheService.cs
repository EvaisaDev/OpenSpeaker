using System.Diagnostics.CodeAnalysis;
using System.Net.Http;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Processing.Text;
namespace OpenSpeaker.Integrations.Twitch
{
	[SuppressMessage("Design", "CA1001", Justification = "Lives for the whole application lifetime.")]
	internal sealed class EmoteCacheService(TwitchAuthService auth, EmoteStripper emoteStripper, IAppLogger? logger = null)
	{
		private readonly TwitchAuthService _auth = auth;
		private readonly EmoteStripper _emoteStripper = emoteStripper;
		private readonly IAppLogger? _logger = logger;
		private readonly HttpClient _http = new();

		public async Task RefreshAsync(string broadcasterId)
		{
			await Task.WhenAll(
				FetchTwitchEmotesAsync(broadcasterId),
				FetchBttvEmotesAsync(broadcasterId),
				FetchFfzEmotesAsync(broadcasterId),
				FetchSevenTvEmotesAsync(broadcasterId)
			).ConfigureAwait(true);
		}

		private async Task<JToken?> GetJsonAsync(string url, string? token = null, string? clientId = null)
		{
			using HttpRequestMessage req = new(HttpMethod.Get, url);
			if (!string.IsNullOrEmpty(token))
			{
				req.Headers.Add("Authorization", $"Bearer {token}");
			}

			if (!string.IsNullOrEmpty(clientId))
			{
				req.Headers.Add("Client-Id", clientId);
			}

			HttpResponseMessage resp = await _http.SendAsync(req).ConfigureAwait(true);
			return !resp.IsSuccessStatusCode ? null : JToken.Parse(await resp.Content.ReadAsStringAsync().ConfigureAwait(true));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task FetchTwitchEmotesAsync(string broadcasterId)
		{
			try
			{
				await _auth.EnsureFreshAsync().ConfigureAwait(true);
				string? token = _auth.GetAccessToken();
				string? clientId = _auth.GetClientId();
				if (string.IsNullOrEmpty(token) || string.IsNullOrEmpty(clientId))
				{
					return;
				}

				List<string> emotes = [];

				if (await GetJsonAsync("https://api.twitch.tv/helix/chat/emotes/global", token, clientId).ConfigureAwait(true) is JObject globalObj)
				{
					emotes.AddRange(globalObj["data"]?.Select(e => e["name"]?.ToString() ?? "").Where(s => s.Length > 0) ?? []);
				}

				if (await GetJsonAsync($"https://api.twitch.tv/helix/chat/emotes?broadcaster_id={broadcasterId}", token, clientId).ConfigureAwait(true) is JObject channelObj)
				{
					emotes.AddRange(channelObj["data"]?.Select(e => e["name"]?.ToString() ?? "").Where(s => s.Length > 0) ?? []);
				}

				_emoteStripper.SetTwitchEmotes(emotes);
				_logger?.Info($"TWITCH :: Loaded {emotes.Count} Twitch emotes");
			}
			catch (Exception ex) { _logger?.Warn($"TWITCH :: Failed to load Twitch emotes: {ex.Message}"); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task FetchBttvEmotesAsync(string broadcasterId)
		{
			try
			{
				List<string> emotes = [];

				if (await GetJsonAsync("https://api.betterttv.net/3/cached/emotes/global").ConfigureAwait(true) is JArray globalArr)
				{
					emotes.AddRange(globalArr.Select(e => e["code"]?.ToString() ?? "").Where(s => s.Length > 0));
				}

				if (await GetJsonAsync($"https://api.betterttv.net/3/cached/users/twitch/{broadcasterId}").ConfigureAwait(true) is JObject obj)
				{
					emotes.AddRange(obj["channelEmotes"]?.Select(e => e["code"]?.ToString() ?? "").Where(s => s.Length > 0) ?? []);
					emotes.AddRange(obj["sharedEmotes"]?.Select(e => e["code"]?.ToString() ?? "").Where(s => s.Length > 0) ?? []);
				}

				_emoteStripper.SetBttvEmotes(emotes);
				_logger?.Info($"TWITCH :: Loaded {emotes.Count} BTTV emotes");
			}
			catch (Exception ex) { _logger?.Warn($"TWITCH :: Failed to load BTTV emotes: {ex.Message}"); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task FetchFfzEmotesAsync(string broadcasterId)
		{
			try
			{
				List<string> emotes = [];

				if (await GetJsonAsync("https://api.frankerfacez.com/v1/set/global").ConfigureAwait(true) is JObject globalObj)
				{
					HashSet<string> defaultSets = globalObj["default_sets"]?.Select(s => s.ToString()).ToHashSet() ?? [];
					if (globalObj["sets"] is JObject sets)
					{
						foreach (JProperty set in sets.Properties())
						{
							if (!defaultSets.Contains(set.Name))
							{
								continue;
							}

							if (set.Value["emoticons"] is JArray emoticons)
							{
								emotes.AddRange(emoticons.Select(e => e["name"]?.ToString() ?? "").Where(s => s.Length > 0));
							}
						}
					}
				}

				if (await GetJsonAsync($"https://api.frankerfacez.com/v1/room/id/{broadcasterId}").ConfigureAwait(true) is JObject channelObj)
				{
					if (channelObj["sets"] is JObject sets)
					{
						foreach (JProperty set in sets.Properties())
						{
							if (set.Value["emoticons"] is JArray emoticons)
							{
								emotes.AddRange(emoticons.Select(e => e["name"]?.ToString() ?? "").Where(s => s.Length > 0));
							}
						}
					}
				}

				_emoteStripper.SetFfzEmotes(emotes);
				_logger?.Info($"TWITCH :: Loaded {emotes.Count} FFZ emotes");
			}
			catch (Exception ex) { _logger?.Warn($"TWITCH :: Failed to load FFZ emotes: {ex.Message}"); }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task FetchSevenTvEmotesAsync(string broadcasterId)
		{
			try
			{
				List<string> emotes = [];

				if (await GetJsonAsync("https://7tv.io/v3/emote-sets/global").ConfigureAwait(true) is JObject globalObj)
				{
					emotes.AddRange(globalObj["emotes"]?.Select(e => e["name"]?.ToString() ?? "").Where(s => s.Length > 0) ?? []);
				}

				if (await GetJsonAsync($"https://7tv.io/v3/users/twitch/{broadcasterId}").ConfigureAwait(true) is JObject channelObj)
				{
					emotes.AddRange(channelObj["emote_set"]?["emotes"]?.Select(e => e["name"]?.ToString() ?? "").Where(s => s.Length > 0) ?? []);
				}

				_emoteStripper.SetSevenTvEmotes(emotes);
				_logger?.Info($"TWITCH :: Loaded {emotes.Count} 7TV emotes");
			}
			catch (Exception ex) { _logger?.Warn($"TWITCH :: Failed to load 7TV emotes: {ex.Message}"); }
		}
	}
}
