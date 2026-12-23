using System.Collections.Concurrent;
using OpenSpeaker.Integrations.Twitch;
using OpenSpeaker.Integrations.Twitch.TwitchEventArgs;

namespace OpenSpeaker.Tests.Fakes
{
	internal sealed class FakeTwitchService : ITwitchService
	{
		public bool IsConnected => true;
		public bool IsChatConnected => true;
		public string BroadcasterId => "1";
		public string BroadcasterLogin => "streamer";
		public ConcurrentQueue<string> SentMessages { get; } = new();
		public Exception? SendFailure { get; set; }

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

		public Task ConnectAsync()
		{
			return Task.CompletedTask;
		}

		public Task DisconnectAsync()
		{
			return Task.CompletedTask;
		}

		public TimeSpan SendDelay { get; set; } = TimeSpan.Zero;

		public async Task SendChatMessageAsync(string message)
		{
			if (SendDelay > TimeSpan.Zero)
			{
				await Task.Delay(SendDelay).ConfigureAwait(false);
			}

			if (SendFailure != null)
			{
				throw SendFailure;
			}

			SentMessages.Enqueue(message);
		}

		public Task<bool> TimeoutUserAsync(string userId, int seconds, string reason)
		{
			return Task.FromResult(true);
		}

		public void RaiseChat(ChatMessageEventArgs e)
		{
			ChatMessage?.Invoke(this, e);
		}

		public void RaiseDeleted(MessageDeletedEventArgs e)
		{
			MessageDeleted?.Invoke(this, e);
		}

		public void RaiseBanned(UserBannedEventArgs e)
		{
			UserBanned?.Invoke(this, e);
		}

		public void SilenceUnusedEventWarnings()
		{
			_ = Follow;
			_ = Sub;
			_ = Resub;
			_ = GiftSub;
			_ = GiftBomb;
			_ = Cheer;
			_ = Raid;
			_ = ChannelPoint;
			_ = HypeTrain;
			_ = Goal;
		}
	}
}
