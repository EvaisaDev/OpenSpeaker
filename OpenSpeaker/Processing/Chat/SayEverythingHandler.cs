using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Services;
using OpenSpeaker.Processing.Text;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Integrations.Twitch;
using OpenSpeaker.Services.Users;
using System.Collections.Concurrent;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Processing.Chat
{
	internal sealed class SayEverythingHandler(
		SettingsRepository settingsRepo,
		UserService userService,
		MessageSanitizer sanitizer,
		ITtsQueue queue,
		VoicePool voicePool,
		ITwitchService twitch,
		ExtensionManager? extensions = null,
		IAppLogger? logger = null,
		VoiceSwitchParser? switchParser = null)
	{
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly UserService _userService = userService;
		private readonly MessageSanitizer _sanitizer = sanitizer;
		private readonly ITtsQueue _queue = queue;
		private readonly VoicePool _voicePool = voicePool;
		private readonly ITwitchService _twitch = twitch;
		private readonly ExtensionManager? _extensions = extensions;
		private readonly IAppLogger? _logger = logger;
		private readonly VoiceSwitchParser? _switchParser = switchParser;

		private string _lastSpeakingUser = string.Empty;
		private readonly ConcurrentDictionary<string, DateTime> _lastSpoke = new();
		private DateTime _lastSpokePrune = DateTime.UtcNow;

		public async Task HandleAsync(string twitchId, string username, string displayName, string message, List<string> roles, bool isCommand = false, bool isReply = false, bool isHighlight = false, bool isSubscriber = false, bool isSelf = false, IReadOnlyList<string>? messageEmotes = null, IReadOnlyList<string>? messageCheermotes = null, UserRecord? user = null, ChatOrderTicket? order = null, TimeSpan? orderWaitLimit = null)
		{
			_logger?.Info($"SAY :: HandleAsync {username}: {message} [isCommand={isCommand}]");
			AppSettings settings = _settingsRepo.GetSettings();
			if (!settings.Enabled) { _logger?.Info("SAY :: Dropped - bot disabled"); return; }

			string prefixCheckMessage = isReply ? MentionStripper.StripLeadingMention(message) : message;
			if (_sanitizer.IsIgnoredPrefix(prefixCheckMessage) && _switchParser?.StartsWithMarker(prefixCheckMessage, username) != true) { _logger?.Info($"SAY :: Dropped - ignored prefix"); return; }

			List<string>? protectedMarkers = [];
			string toSanitize = _switchParser?.ProtectMarkers(message, username, out protectedMarkers) ?? message;
			string sanitized = VoiceSwitchParser.RestoreMarkers(_sanitizer.Sanitize(toSanitize, true, messageEmotes, messageCheermotes), protectedMarkers).Trim();
			_logger?.Info($"SAY :: Sanitized='{sanitized}'");
			if (string.IsNullOrWhiteSpace(sanitized)) { _logger?.Info("SAY :: Dropped - sanitized to empty"); return; }

			user ??= await _userService.GetOrCreateAsync(twitchId, username).ConfigureAwait(true);
			_logger?.Info($"SAY :: User lookup: TwitchId={twitchId} Username={user.Username} IsIgnored={user.IsIgnored} IsForced={user.IsForced} IsRegular={user.IsRegular} IsSubscribed={user.IsSubscribed} Role={user.Role}");
			_logger?.Info($"SAY :: Roles from Twitch: [{string.Join(", ", roles)}]");
			_logger?.Info($"SAY :: Settings: AllowEveryone={settings.AllowEveryone} AllowSubs={settings.AllowSubscribers} AllowMods={settings.AllowModerators} AllowVIPs={settings.AllowVIPs} AllowRegulars={settings.AllowRegulars}");
			if (user.IsSubscribed != isSubscriber)
			{
				await _userService.UpdateSubscribedAsync(twitchId, isSubscriber).ConfigureAwait(true);
			}

			if (!PermissionChecker.CanSpeak(user, roles, settings))
			{
				_logger?.Info($"SAY :: Dropped - no permission (IsIgnored={user.IsIgnored} IsForced={user.IsForced})");
				if (isCommand && !string.IsNullOrWhiteSpace(settings.NotAllowedText))
				{
					_twitch.SendChatMessageAsync(settings.NotAllowedText).Forget(_logger, "Not allowed reply");
				}

				return;
			}

			if (order != null)
			{
				await order.WaitTurnAsync(orderWaitLimit ?? TimeSpan.FromSeconds(10)).ConfigureAwait(true);
			}

			if (settings.CooldownSeconds > 0)
			{
				DateTime now = DateTime.UtcNow;
				if (_lastSpoke.TryGetValue(twitchId, out DateTime last) && (now - last).TotalSeconds < settings.CooldownSeconds)
				{ _logger?.Info($"SAY :: Dropped - cooldown ({settings.CooldownSeconds}s)"); return; }
				_lastSpoke[twitchId] = now;

				if ((now - _lastSpokePrune).TotalSeconds > settings.CooldownSeconds)
				{
					_lastSpokePrune = now;
					foreach (KeyValuePair<string, DateTime> entry in _lastSpoke)
					{
						if ((now - entry.Value).TotalSeconds >= settings.CooldownSeconds)
						{
							_ = _lastSpoke.TryRemove(entry.Key, out _);
						}
					}
				}
			}

			if (_extensions is { HasMessageFilters: true })
			{
				MessageFilterContext ctx = new(
					twitchId, username, displayName, user.Nickname,
					isSubscriber,
					roles.Contains(UserRoles.Moderator, StringComparer.OrdinalIgnoreCase),
					roles.Contains(UserRoles.VIP, StringComparer.OrdinalIgnoreCase),
					roles.Contains(UserRoles.Broadcaster, StringComparer.OrdinalIgnoreCase),
					user.IsRegular, user.IsIgnored, user.IsForced, isSelf
				);
				sanitized = await _extensions.ProcessMessageAsync(ctx, sanitized).ConfigureAwait(true);
				if (string.IsNullOrWhiteSpace(sanitized)) { _logger?.Info("SAY :: Dropped - extension filtered"); return; }
			}

			string finalText;
			if (settings.SayUsername)
			{
				string displayNameForSpeech = settings.ReplaceNameWithNickname && !string.IsNullOrEmpty(user.Nickname)
					? user.Nickname : displayName;
				bool skipUsername = settings.OnlySayUsernameIfDifferent && _lastSpeakingUser.Equals(username, StringComparison.OrdinalIgnoreCase);
				finalText = skipUsername ? sanitized : $"{displayNameForSpeech} {settings.SayUsernamePrefix} {sanitized}";
			}
			else
			{
				finalText = sanitized;
			}

			_lastSpeakingUser = username;

			TtsQueueItem item = new() { Text = finalText, UserId = twitchId, Username = username };
			_logger?.Info($"SAY :: Enqueueing '{finalText}' AliasName='{user.AliasName}' DefaultAlias='{settings.DefaultVoiceAlias}'");

			if (isHighlight && settings.UseHighlightVoice && !string.IsNullOrEmpty(settings.HighlightVoiceAlias))
			{
				item.VoiceAliasName = settings.HighlightVoiceAlias;
				_queue.Enqueue(item);
				return;
			}

			if (!string.IsNullOrEmpty(user.AliasName))
			{
				item.VoiceAliasName = user.AliasName;
			}
			else if (settings.StickyRandomVoice)
			{
				if (!string.IsNullOrEmpty(user.StickyVoiceId))
				{
					item.StickyVoiceId = user.StickyVoiceId;
					item.StickyVoiceEngineId = user.StickyVoiceEngineId;
				}
				else
				{
					(string EngineId, VoiceInfo Voice)? pick = await _voicePool.GetRandomAsync().ConfigureAwait(true);
					if (pick.HasValue)
					{
						await _userService.SetStickyRandomVoiceAsync(twitchId, pick.Value.Voice.Id, pick.Value.EngineId).ConfigureAwait(true);
						item.StickyVoiceId = pick.Value.Voice.Id;
						item.StickyVoiceEngineId = pick.Value.EngineId;
					}
					else
					{
						item.VoiceAliasName = settings.DefaultVoiceAlias;
					}
				}
			}
			else
			{
				item.VoiceAliasName = settings.DefaultVoiceAlias;
			}

			_queue.Enqueue(item);
		}
	}
}
