using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging.Abstractions;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Services.Users;
using OpenSpeaker.Integrations.Twitch.TwitchEventArgs;
using TwitchLib.Api;
using TwitchLib.Api.Core.Enums;
using TwitchLib.EventSub.Core.EventArgs.Channel;
using TwitchLib.EventSub.Websockets;
using TwitchLib.EventSub.Websockets.Core.EventArgs;
using System.Net.Http;
using System.Text.Json;
using OpenSpeaker.Models;
using TwitchLib.Api.Helix.Models.Moderation.GetModerators;
using TwitchLib.Api.Helix.Models.Subscriptions;
using TwitchLib.EventSub.Core.SubscriptionTypes.Channel;
namespace OpenSpeaker.Integrations.Twitch
{
	internal sealed class TwitchEventSubService(TwitchAuthService auth, EmoteCacheService emoteCache, IAppLogger? logger = null) : ITwitchService, IDisposable
	{
		private readonly TwitchAuthService _auth = auth;
		private readonly EmoteCacheService _emoteCache = emoteCache;
		private readonly IAppLogger? _logger = logger;
		private EventSubWebsocketClient? _wsClient;
		private TwitchAPI? _api;
		private bool _hasConnectedOnce;
		private readonly System.Collections.Concurrent.ConcurrentDictionary<string, DateTime> _sentMessageIds = new();

		public bool IsConnected => IsChatConnected;
		public bool IsChatConnected { get; private set; }
		public string BroadcasterId => _auth.GetUserId() ?? string.Empty;
		public string BroadcasterLogin => _auth.GetLogin() ?? string.Empty;

		public event EventHandler<ChatMessageEventArgs>? ChatMessage;
		public event EventHandler<FollowEventArgs>? Follow;
		public event EventHandler<SubEventArgs>? Sub;
		public event EventHandler<ResubEventArgs>? Resub;
		public event EventHandler<GiftSubEventArgs>? GiftSub;
		public event EventHandler<GiftBombEventArgs>? GiftBomb;
		public event EventHandler<CheerEventArgs>? Cheer;
		public event EventHandler<RaidEventArgs>? Raid;
		public event EventHandler<ChannelPointEventArgs>? ChannelPoint;
		public event EventHandler<HypeTrainEventArgs>? HypeTrain;
		public event EventHandler<GoalEventArgs>? Goal;
		public event EventHandler<MessageDeletedEventArgs>? MessageDeleted;
		public event EventHandler<UserBannedEventArgs>? UserBanned;

		public async Task ConnectAsync()
		{
			await _auth.EnsureFreshAsync().ConfigureAwait(true);
			_logger?.Info($"TWITCH :: ConnectAsync called. HasValidAccount={_auth.HasValidAccount()} BroadcasterId={BroadcasterId}");
			if (!_auth.HasValidAccount())
			{
				return;
			}

			_wsClient = new EventSubWebsocketClient(NullLoggerFactory.Instance);
			_wsClient.WebsocketConnected += OnWebsocketConnected;
			_wsClient.WebsocketDisconnected += OnWebsocketDisconnected;
			_wsClient.ChannelChatMessage += OnChatMessage;
			_wsClient.ChannelFollow += OnFollow;
			_wsClient.ChannelSubscribe += OnSub;
			_wsClient.ChannelSubscriptionMessage += OnResub;
			_wsClient.ChannelSubscriptionGift += OnGiftSub;
			_wsClient.ChannelCheer += OnCheer;
			_wsClient.ChannelRaid += OnRaid;
			_wsClient.ChannelPointsCustomRewardRedemptionAdd += OnChannelPoint;
			_wsClient.ChannelHypeTrainProgressV2 += OnHypeTrain;
			_wsClient.ChannelGoalProgress += OnGoalProgress;
			_wsClient.ChannelChatMessageDelete += OnMessageDeleted;
			_wsClient.ChannelBan += OnUserBanned;

			_ = await _wsClient.ConnectAsync().ConfigureAwait(true);
		}

		public async Task DisconnectAsync()
		{
			IsChatConnected = false;
			_hasConnectedOnce = false;
			if (_wsClient != null)
			{
				_ = await _wsClient.DisconnectAsync().ConfigureAwait(true);
				_wsClient = null;
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task SendChatMessageAsync(string message)
		{
			string broadcasterId = BroadcasterId;
			try
			{
				await _auth.EnsureFreshAsync().ConfigureAwait(true);
			}
			catch (Exception ex)
			{
				_logger?.Warn($"TWITCH :: Failed to refresh token before sending chat message: {ex.Message}");
				return;
			}

			TwitchAccountInfo? sender = _auth.HasBotAccount() ? _auth.GetBotAccount() : _auth.GetAccount();
			string? accessToken = sender?.AccessToken;
			string? clientId = sender?.ClientId;
			string? senderId = sender?.UserId;
			if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(senderId) || string.IsNullOrEmpty(broadcasterId))
			{
				_logger?.Warn($"TWITCH :: Send chat message aborted, missing credentials (hasToken={!string.IsNullOrEmpty(accessToken)}, hasClientId={!string.IsNullOrEmpty(clientId)}, hasSenderId={!string.IsNullOrEmpty(senderId)}, hasBroadcasterId={!string.IsNullOrEmpty(broadcasterId)})");
				return;
			}
			try
			{
				HttpClient http = OpenSpeaker.Infrastructure.Http.HttpClientFactory.GetClient("twitch-helix");
				string body = System.Text.Json.JsonSerializer.Serialize(new { broadcaster_id = broadcasterId, sender_id = senderId, message });
				using HttpRequestMessage req = new(System.Net.Http.HttpMethod.Post, "https://api.twitch.tv/helix/chat/messages")
				{
					Content = new System.Net.Http.StringContent(body, System.Text.Encoding.UTF8, "application/json")
				};
				req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
				req.Headers.Add("Client-Id", clientId);
				HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(true);
				string respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
				if (!resp.IsSuccessStatusCode)
				{
					_logger?.Warn($"TWITCH :: Send chat message failed ({(int)resp.StatusCode}): {respBody}");
					return;
				}
				using JsonDocument doc = System.Text.Json.JsonDocument.Parse(respBody);
				if (doc.RootElement.TryGetProperty("data", out JsonElement data) && data.GetArrayLength() > 0)
				{
					string? messageId = data[0].TryGetProperty("message_id", out JsonElement idProp) ? idProp.GetString() : null;
					if (!string.IsNullOrEmpty(messageId))
					{
						TrackSentMessageId(messageId);
					}
				}
			}
			catch (Exception ex) { _logger?.Warn($"TWITCH :: Failed to send chat message: {ex.Message}"); }
		}

		private void TrackSentMessageId(string messageId)
		{
			DateTime cutoff = DateTime.UtcNow.AddSeconds(-30);
			foreach (KeyValuePair<string, DateTime> kv in _sentMessageIds)
			{
				if (kv.Value < cutoff)
				{
					_ = _sentMessageIds.TryRemove(kv.Key, out _);
				}
			}

			_sentMessageIds[messageId] = DateTime.UtcNow;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<bool> TimeoutUserAsync(string userId, int seconds, string reason)
		{
			string broadcasterId = BroadcasterId;
			await _auth.EnsureFreshAsync().ConfigureAwait(true);
			TwitchAccountInfo? account = _auth.GetAccount();
			string? accessToken = account?.AccessToken;
			string? clientId = account?.ClientId;
			string? moderatorId = account?.UserId;
			if (string.IsNullOrEmpty(accessToken) || string.IsNullOrEmpty(clientId) || string.IsNullOrEmpty(moderatorId) || string.IsNullOrEmpty(broadcasterId) || string.IsNullOrEmpty(userId))
			{
				return false;
			}

			try
			{
				HttpClient http = OpenSpeaker.Infrastructure.Http.HttpClientFactory.GetClient("twitch-helix");
				string body = System.Text.Json.JsonSerializer.Serialize(new { data = new { user_id = userId, duration = seconds, reason } });
				using HttpRequestMessage req = new(System.Net.Http.HttpMethod.Post,
					$"https://api.twitch.tv/helix/moderation/bans?broadcaster_id={broadcasterId}&moderator_id={moderatorId}")
				{
					Content = new System.Net.Http.StringContent(body, System.Text.Encoding.UTF8, "application/json")
				};
				req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", accessToken);
				req.Headers.Add("Client-Id", clientId);
				HttpResponseMessage resp = await http.SendAsync(req).ConfigureAwait(true);
				if (!resp.IsSuccessStatusCode)
				{
					string respBody = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
					_logger?.Warn($"TWITCH :: Timeout user {userId} failed ({(int)resp.StatusCode}): {respBody}");
					return false;
				}
				return true;
			}
			catch (Exception ex)
			{
				_logger?.Warn($"TWITCH :: Failed to timeout user {userId}: {ex.Message}");
				return false;
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task OnWebsocketConnected(object? sender, WebsocketConnectedArgs e)
		{
			IsChatConnected = true;
			string broadcasterId = BroadcasterId;
			_logger?.Info($"TWITCH :: WebSocket connected. IsRequestedReconnect={e.IsRequestedReconnect} BroadcasterId={broadcasterId} SessionId={_wsClient?.SessionId}");
			if (string.IsNullOrEmpty(broadcasterId)) { _logger?.Warn("TWITCH :: BroadcasterId is empty, aborting subscription"); return; }

			if (!e.IsRequestedReconnect)
			{
				await _auth.EnsureFreshAsync().ConfigureAwait(true);
				_api = new TwitchAPI();
				_api.Settings.ClientId = _auth.GetClientId() ?? string.Empty;
				_api.Settings.AccessToken = _auth.GetAccessToken() ?? string.Empty;
				_logger?.Info($"TWITCH :: Subscribing to events with ClientId={_auth.GetClientId()} TokenLength={_auth.GetAccessToken()?.Length ?? 0}");

				await SubscribeToEvents(_api, broadcasterId, _wsClient!.SessionId).ConfigureAwait(true);

				if (!_hasConnectedOnce)
				{
					_hasConnectedOnce = true;
					await _emoteCache.RefreshAsync(broadcasterId).ConfigureAwait(true);

					_logger?.Info("TWITCH :: Twitch Account Connected");

					string login = _auth.GetLogin() ?? broadcasterId;
					string displayName = _auth.GetDisplayName() ?? login;

					try
					{
						GetModeratorsResponse modsResponse = await _api.Helix.Moderation.GetModeratorsAsync(broadcasterId).ConfigureAwait(true);
						_logger?.Info($"TWITCH :: Found {modsResponse.Data.Length} moderators for the channel {login}");
					}
					catch (Exception ex) { _logger?.Warn($"TWITCH :: Failed to fetch moderators: {ex.Message}"); }

					try
					{
						GetBroadcasterSubscriptionsResponse subsResponse = await _api.Helix.Subscriptions.GetBroadcasterSubscriptionsAsync(broadcasterId).ConfigureAwait(true);
						_logger?.Info($"TWITCH :: {displayName} has {subsResponse.Total} subscriptions.");
					}
					catch (Exception ex) { _logger?.Warn($"TWITCH :: Failed to fetch subscriptions: {ex.Message}"); }

					_logger?.Info("TWITCH :: Twitch PubSub Connected");
					_logger?.Info("TWITCH :: Twitch Chat Client Connected");
				}
				else
				{
					_logger?.Info("TWITCH :: Reconnected");
				}
			}
		}

		private async Task SubscribeToEvents(TwitchAPI api, string broadcasterId, string sessionId)
		{
			Dictionary<string, string> conditions = new() { ["broadcaster_user_id"] = broadcasterId };

			await Subscribe(api, "channel.chat.message", "1", new Dictionary<string, string> { ["broadcaster_user_id"] = broadcasterId, ["user_id"] = broadcasterId }, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.follow", "2", new Dictionary<string, string> { ["broadcaster_user_id"] = broadcasterId, ["moderator_user_id"] = broadcasterId }, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.subscribe", "1", conditions, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.subscription.message", "1", conditions, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.subscription.gift", "1", conditions, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.cheer", "1", conditions, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.raid", "1", new Dictionary<string, string> { ["to_broadcaster_user_id"] = broadcasterId }, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.channel_points_custom_reward_redemption.add", "1", conditions, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.hype_train.progress", "1", conditions, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.goal.progress", "1", conditions, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.chat.message_delete", "1", new Dictionary<string, string> { ["broadcaster_user_id"] = broadcasterId, ["user_id"] = broadcasterId }, sessionId).ConfigureAwait(true);
			await Subscribe(api, "channel.ban", "1", conditions, sessionId).ConfigureAwait(true);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task Subscribe(TwitchAPI api, string type, string version, Dictionary<string, string> conditions, string sessionId)
		{
			try
			{
				_ = await api.Helix.EventSub.CreateEventSubSubscriptionAsync(type, version, conditions, EventSubTransportMethod.Websocket, sessionId).ConfigureAwait(true);
				_logger?.Info($"TWITCH :: Subscribed to {type} v{version}");
			}
			catch (Exception ex)
			{
				_logger?.Warn($"TWITCH :: EventSub subscription failed for {type}: {ex.Message}");
			}
		}

		private async Task OnWebsocketDisconnected(object? sender, WebsocketDisconnectedArgs e)
		{
			IsChatConnected = false;
			_logger?.Warn("TWITCH :: WebSocket disconnected, reconnecting in 5s...");
			await Task.Delay(5000).ConfigureAwait(true);
			if (_wsClient != null)
			{
				while (!await _wsClient.ReconnectAsync().ConfigureAwait(true))
				{
					await Task.Delay(1000).ConfigureAwait(true);
				}
			}
		}

		private async Task OnChatMessage(object? sender, ChannelChatMessageArgs e)
		{
			ChannelChatMessage msg = e.Payload.Event;
			_logger?.Info($"TWITCH :: Raw chat message from {msg.ChatterUserLogin}: {msg.Message.Text}");

			bool isLeadModerator = msg.Badges?.Any(b => string.Equals(b.SetId, "lead_moderator", StringComparison.OrdinalIgnoreCase)) == true;
			List<string> roles = PermissionChecker.DetermineRoles(msg.IsBroadcaster, msg.IsModerator || isLeadModerator, msg.IsSubscriber, msg.IsVip);

			List<string> messageEmotes = msg.Message.Fragments?
				.Where(f => f.Type == "emote")
				.Select(f => f.Text)
				.ToList() ?? [];
			List<string> messageCheermotes = msg.Message.Fragments?
				.Where(f => f.Type == "cheermote")
				.Select(f => f.Text)
				.ToList() ?? [];

			bool isSelf = _sentMessageIds.TryRemove(msg.MessageId, out _);

			ChatMessage?.Invoke(this, new ChatMessageEventArgs
			{
				UserId = msg.ChatterUserId,
				Username = msg.ChatterUserLogin,
				DisplayName = msg.ChatterUserName,
				Message = msg.Message.Text,
				IsCheer = msg.Cheer != null,
				Bits = msg.Cheer?.Bits ?? 0,
				Roles = roles,
				IsSubscriber = msg.IsSubscriber,
				IsHighlight = msg.MessageType == "channel_points_highlighted",
				IsReply = msg.Reply != null,
				MessageEmotes = messageEmotes,
				MessageCheermotes = messageCheermotes,
				IsSelf = isSelf,
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnFollow(object? sender, ChannelFollowArgs e)
		{
			ChannelFollow ev = e.Payload.Event;
			Follow?.Invoke(this, new FollowEventArgs { UserId = ev.UserId, Username = ev.UserLogin });
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnSub(object? sender, ChannelSubscribeArgs e)
		{
			ChannelSubscribe ev = e.Payload.Event;
			Sub?.Invoke(this, new SubEventArgs { UserId = ev.UserId, Username = ev.UserLogin, Tier = ev.Tier, IsGift = ev.IsGift });
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnResub(object? sender, ChannelSubscriptionMessageArgs e)
		{
			ChannelSubscriptionMessage ev = e.Payload.Event;
			Resub?.Invoke(this, new ResubEventArgs
			{
				UserId = ev.UserId,
				Username = ev.UserLogin,
				Tier = ev.Tier,
				CumulativeMonths = ev.CumulativeMonths,
				Message = ev.Message?.Text ?? string.Empty
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnGiftSub(object? sender, ChannelSubscriptionGiftArgs e)
		{
			ChannelSubscriptionGift ev = e.Payload.Event;
			if (ev.IsAnonymous || ev.Total > 1)
			{
				GiftBomb?.Invoke(this, new GiftBombEventArgs
				{
					GiverId = ev.UserId ?? "anonymous",
					GiverUsername = ev.UserLogin ?? "anonymous",
					GiftCount = ev.Total,
					Tier = ev.Tier
				});
			}
			else
			{
				GiftSub?.Invoke(this, new GiftSubEventArgs
				{
					GiverId = ev.UserId ?? "anonymous",
					GiverUsername = ev.UserLogin ?? "anonymous",
					Tier = ev.Tier
				});
			}
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnCheer(object? sender, ChannelCheerArgs e)
		{
			ChannelCheer ev = e.Payload.Event;
			Cheer?.Invoke(this, new CheerEventArgs
			{
				UserId = ev.UserId ?? string.Empty,
				Username = ev.UserLogin ?? "anonymous",
				Bits = ev.Bits,
				Message = ev.Message
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnRaid(object? sender, ChannelRaidArgs e)
		{
			ChannelRaid ev = e.Payload.Event;
			Raid?.Invoke(this, new RaidEventArgs
			{
				FromUserId = ev.FromBroadcasterUserId,
				FromUsername = ev.FromBroadcasterUserLogin,
				ViewerCount = ev.Viewers
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnChannelPoint(object? sender, ChannelPointsCustomRewardRedemptionArgs e)
		{
			ChannelPointsCustomRewardRedemption ev = e.Payload.Event;
			ChannelPoint?.Invoke(this, new ChannelPointEventArgs
			{
				UserId = ev.UserId,
				Username = ev.UserLogin,
				RewardId = ev.Reward.Id,
				RewardTitle = ev.Reward.Title,
				RewardCost = ev.Reward.Cost,
				Input = ev.UserInput
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnHypeTrain(object? sender, ChannelHypeTrainProgressV2Args e)
		{
			HypeTrainProgressV2 ev = e.Payload.Event;
			HypeTrain?.Invoke(this, new HypeTrainEventArgs
			{
				Level = ev.Level,
				Progress = ev.Progress,
				Total = ev.Goal
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnGoalProgress(object? sender, ChannelGoalProgressArgs e)
		{
			ChannelGoalProgress ev = e.Payload.Event;
			Goal?.Invoke(this, new GoalEventArgs
			{
				CurrentAmount = ev.CurrentAmount,
				TargetAmount = ev.TargetAmount,
				Type = ev.Type
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnMessageDeleted(object? sender, ChannelChatMessageDeleteArgs e)
		{
			ChannelChatMessageDelete ev = e.Payload.Event;
			MessageDeleted?.Invoke(this, new MessageDeletedEventArgs
			{
				UserId = ev.TargetUserId,
				Username = ev.TargetUserLogin,
				MessageId = ev.MessageId
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private async Task OnUserBanned(object? sender, ChannelBanArgs e)
		{
			ChannelBan ev = e.Payload.Event;
			UserBanned?.Invoke(this, new UserBannedEventArgs
			{
				UserId = ev.UserId,
				Username = ev.UserLogin,
				IsPermanent = ev.IsPermanent
			});
			await Task.CompletedTask.ConfigureAwait(true);
		}

		public void Dispose()
		{
			DisconnectAsync().GetAwaiter().GetResult();
		}
	}
}
