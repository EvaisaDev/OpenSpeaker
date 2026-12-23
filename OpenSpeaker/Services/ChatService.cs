using System.Diagnostics.CodeAnalysis;
using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Integrations.Twitch;
using OpenSpeaker.Services.Users;
namespace OpenSpeaker.Services
{
	internal sealed class ChatService
	{
		private readonly ITwitchService _twitch;
		private readonly Processing.Chat.BuiltInCommandHandler _builtIn;
		private readonly Processing.Chat.CustomCommandHandler _custom;
		private readonly Processing.Chat.WordDictionaryCommandHandler _wordDictionaryCommands;
		private readonly Processing.Chat.SayEverythingHandler _sayEverything;
		private readonly UserService _userService;
		private readonly SettingsRepository _settingsRepo;
		private readonly ITtsQueue _queue;
		private readonly ExtensionManager? _extensions;
		private readonly IAppLogger? _logger;
		private static readonly TimeSpan OrderWaitLimit = TimeSpan.FromSeconds(10);
		private readonly Processing.Chat.ChatOrderGate _order = new();
		private int _pending;

		public int PendingWork => Volatile.Read(ref _pending);

		public ChatService(
			ITwitchService twitch,
			Processing.Chat.BuiltInCommandHandler builtIn,
			Processing.Chat.CustomCommandHandler custom,
			Processing.Chat.WordDictionaryCommandHandler wordDictionaryCommands,
			Processing.Chat.SayEverythingHandler sayEverything,
			UserService userService,
			SettingsRepository settingsRepo,
			ITtsQueue queue,
			ExtensionManager? extensions = null,
			IAppLogger? logger = null)
		{
			_twitch = twitch;
			_builtIn = builtIn;
			_custom = custom;
			_wordDictionaryCommands = wordDictionaryCommands;
			_sayEverything = sayEverything;
			_userService = userService;
			_settingsRepo = settingsRepo;
			_queue = queue;
			_extensions = extensions;
			_logger = logger;

			_twitch.ChatMessage += OnChatMessage;
			_twitch.MessageDeleted += OnMessageDeleted;
			_twitch.UserBanned += OnUserBanned;
		}

		private void OnChatMessage(object? sender, Integrations.Twitch.TwitchEventArgs.ChatMessageEventArgs e)
		{
			Processing.Chat.ChatOrderTicket ticket = _order.Take();
			_ = Interlocked.Increment(ref _pending);
			_ = Task.Run(() => RunChatMessageAsync(e, ticket));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task RunChatMessageAsync(Integrations.Twitch.TwitchEventArgs.ChatMessageEventArgs e, Processing.Chat.ChatOrderTicket ticket)
		{
			try
			{
				await HandleChatMessageAsync(e, ticket).ConfigureAwait(true);
			}
			catch (Exception ex)
			{
				_logger?.Error($"CHAT :: Message handling failed: {ex.Message}");
			}
			finally
			{
				ticket.Complete(OrderWaitLimit);
				_ = Interlocked.Decrement(ref _pending);
			}
		}

		private async Task HandleChatMessageAsync(Integrations.Twitch.TwitchEventArgs.ChatMessageEventArgs e, Processing.Chat.ChatOrderTicket ticket)
		{
			_logger?.Info($"CHAT :: Message from {e.Username}: {e.Message}");
			UserRecord user = await _userService.GetOrCreateAsync(e.UserId, e.Username).ConfigureAwait(true);
			_userService.TouchLastActiveAsync(user, e.Username).Forget(_logger, "TouchLastActive");

			await NotifyChatObserversAsync(e, user).ConfigureAwait(true);

			string matchMessage = e.IsReply ? Processing.Text.MentionStripper.StripLeadingMention(e.Message) : e.Message;
			if (matchMessage != e.Message)
			{
				_logger?.Info($"CHAT :: Reply mention stripped for matching → '{matchMessage}'");
			}

			if (await _builtIn.HandleAsync(e.UserId, e.Username, e.Roles, matchMessage).ConfigureAwait(true)) { _logger?.Info("CHAT :: Handled as built-in command"); return; }
			if (await _wordDictionaryCommands.HandleAsync(e.UserId, e.Username, e.Roles, matchMessage).ConfigureAwait(true)) { _logger?.Info("CHAT :: Handled as word dictionary command"); return; }
			if (await _custom.HandleAsync(e.UserId, e.Username, e.Roles, matchMessage).ConfigureAwait(true)) { _logger?.Info("CHAT :: Handled as custom command"); return; }

			AppSettings settings = _settingsRepo.GetSettings();
			_logger?.Info($"CHAT :: Mode={settings.Mode} Enabled={settings.Enabled}");
			if (settings.Mode == TtsModes.Everything)
			{
				await _sayEverything.HandleAsync(e.UserId, e.Username, e.DisplayName, e.Message, e.Roles, isReply: e.IsReply, isHighlight: e.IsHighlight, isSubscriber: e.IsSubscriber, isSelf: e.IsSelf, messageEmotes: e.MessageEmotes, messageCheermotes: e.MessageCheermotes, user: user, order: ticket, orderWaitLimit: OrderWaitLimit).ConfigureAwait(true);
			}
			else if (settings.Mode == TtsModes.Command)
			{
				foreach (string cmd in settings.TtsCommands)
				{
					if (matchMessage.StartsWith(cmd, StringComparison.OrdinalIgnoreCase))
					{
						string text = matchMessage[cmd.Length..].Trim();
						if (!string.IsNullOrEmpty(text))
						{
							await _sayEverything.HandleAsync(e.UserId, e.Username, e.DisplayName, text, e.Roles, isCommand: true, isSelf: e.IsSelf, messageEmotes: e.MessageEmotes, messageCheermotes: e.MessageCheermotes, user: user, order: ticket, orderWaitLimit: OrderWaitLimit).ConfigureAwait(true);
						}

						break;
					}
				}
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task NotifyChatObserversAsync(Integrations.Twitch.TwitchEventArgs.ChatMessageEventArgs e, UserRecord user)
		{
			if (_extensions is not { HasChatObservers: true })
			{
				return;
			}

			try
			{
				MessageFilterContext ctx = new(
					e.UserId, e.Username, e.DisplayName, user.Nickname,
					e.IsSubscriber,
					e.Roles.Contains(UserRoles.Moderator, StringComparer.OrdinalIgnoreCase),
					e.Roles.Contains(UserRoles.VIP, StringComparer.OrdinalIgnoreCase),
					e.Roles.Contains(UserRoles.Broadcaster, StringComparer.OrdinalIgnoreCase),
					user.IsRegular, user.IsIgnored, user.IsForced, e.IsSelf
				);
				await _extensions.ObserveMessageAsync(ctx, e.Message).ConfigureAwait(true);
			}
			catch (Exception ex) { _logger?.Error($"CHAT :: OnChat observer error: {ex.Message}"); }
		}

		private void OnMessageDeleted(object? sender, Integrations.Twitch.TwitchEventArgs.MessageDeletedEventArgs e)
		{
			AppSettings settings = _settingsRepo.GetSettings();
			if (settings.StopOnMessageDeleted)
			{
				_queue.StopUser(e.UserId);
			}

			if (settings.SkipOnMessageDeleted)
			{
				SkipUserNowAndAfterPending(e.UserId);
			}
		}

		private void SkipUserNowAndAfterPending(string userId)
		{
			_queue.SkipUser(userId);
			_ = Interlocked.Increment(ref _pending);
			_ = _order.Tail.ContinueWith(
				previous =>
				{
					try
					{
						_queue.SkipUser(userId);
					}
					finally
					{
						_ = Interlocked.Decrement(ref _pending);
					}
				},
				CancellationToken.None,
				TaskContinuationOptions.None,
				TaskScheduler.Default);
		}

		private void OnUserBanned(object? sender, Integrations.Twitch.TwitchEventArgs.UserBannedEventArgs e)
		{
			AppSettings settings = _settingsRepo.GetSettings();
			if (e.IsPermanent)
			{
				if (settings.StopOnUserBanned)
				{
					_queue.StopUser(e.UserId);
				}

				if (settings.SkipOnUserBanned)
				{
					SkipUserNowAndAfterPending(e.UserId);
				}
			}
			else
			{
				if (settings.StopOnUserTimedOut)
				{
					_queue.StopUser(e.UserId);
				}

				if (settings.SkipOnUserTimedOut)
				{
					SkipUserNowAndAfterPending(e.UserId);
				}
			}
		}
	}
}
