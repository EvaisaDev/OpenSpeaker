using System.Globalization;
using OpenSpeaker.Data;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Services;
using OpenSpeaker.Speech.TTS;
using OpenSpeaker.Integrations.Twitch;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Services.Users;
namespace OpenSpeaker.Processing.Chat
{
	internal sealed class BuiltInCommandHandler(
		SettingsRepository settingsRepo,
		ITtsQueue queue,
		UserService userService,
		UserRepository userRepo,
		TtsEngineRegistry engineRegistry,
		CustomCommandRepository customCommandRepo,
		ITwitchService twitch,
		VoicePool voicePool) : IChatCommandHandler
	{
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly ITtsQueue _queue = queue;
		private readonly UserService _userService = userService;
		private readonly UserRepository _userRepo = userRepo;
		private readonly TtsEngineRegistry _engineRegistry = engineRegistry;
		private readonly CustomCommandRepository _customCommandRepo = customCommandRepo;
		private readonly ITwitchService _twitch = twitch;
		private readonly VoicePool _voicePool = voicePool;

		private Task Reply(AppSettings settings, BuiltInCommandConfig cfg, Dictionary<string, string>? values = null)
		{
			if (settings.SilenceCommandOutput)
			{
				return Task.CompletedTask;
			}

			string text = RenderReply(cfg.Reply, values);
			if (!string.IsNullOrWhiteSpace(text))
			{
				_twitch.SendChatMessageAsync(text).Forget(null, "Chat reply");
			}

			return Task.CompletedTask;
		}

		private static string RenderReply(string template, Dictionary<string, string>? values)
		{
			if (string.IsNullOrEmpty(template) || values == null)
			{
				return template ?? string.Empty;
			}

			string text = template;
			foreach ((string? key, string? value) in values)
			{
				text = text.Replace("{" + key + "}", value, StringComparison.OrdinalIgnoreCase);
			}

			return text;
		}

		private static IEnumerable<string> SplitKeywords(string keyword)
		{
			return keyword.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
				   .Where(k => k.Length > 0);
		}

		private static bool IsAllowed(BuiltInCommandConfig cfg, List<string> roles)
		{
			return roles.Contains(UserRoles.Broadcaster) || cfg.AllowedRoles.Any(roles.Contains);
		}

		public async Task<bool> HandleAsync(string twitchId, string username, List<string> roles, string rawMessage)
		{
			AppSettings settings = _settingsRepo.GetSettings();

			if (!rawMessage.StartsWith(settings.BuiltInCommandName, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			string rest = rawMessage[settings.BuiltInCommandName.Length..].Trim();
			if (rest.Length == 0)
			{
				return true;
			}

			IOrderedEnumerable<(BuiltInCommandConfig cfg, string kw)> candidates = BuiltInCommandCatalog.Resolve(settings)
				.Where(c => c.Enabled)
				.SelectMany(c => SplitKeywords(c.Keyword).Select(kw => (cfg: c, kw)))
				.OrderByDescending(x => x.kw.Length);

			BuiltInCommandConfig? match = null;
			string[] args = [];
			foreach ((BuiltInCommandConfig? cfg, string? kw) in candidates)
			{
				if (rest.Equals(kw, StringComparison.OrdinalIgnoreCase))
				{
					match = cfg;
					args = [];
					break;
				}
				if (rest.StartsWith(kw + " ", StringComparison.OrdinalIgnoreCase))
				{
					match = cfg;
					args = rest[kw.Length..].Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
					break;
				}
			}

			if (match == null)
			{
				return false;
			}

			bool selfReset = match.Id == "random_reset" && (args.Length == 0 || args[0].Equals(username, StringComparison.OrdinalIgnoreCase));
			if (!IsAllowed(match, roles) && !selfReset)
			{
				return true;
			}

			await Execute(match.Id, match, settings, username, args).ConfigureAwait(true);
			return true;
		}

		private async Task Execute(string id, BuiltInCommandConfig cfg, AppSettings settings, string username, string[] args)
		{
			switch (id)
			{
				case "pause":
					_queue.Pause();
					await Reply(settings, cfg).ConfigureAwait(true);
					break;

				case "resume":
					_queue.Resume();
					await Reply(settings, cfg).ConfigureAwait(true);
					break;

				case "clear":
					_queue.Clear();
					await Reply(settings, cfg).ConfigureAwait(true);
					break;

				case "stop":
					_queue.Stop();
					await Reply(settings, cfg).ConfigureAwait(true);
					break;

				case "mode":
					if (args.Length == 0)
					{
						break;
					}

					bool modeAll = args[0].Equals("all", StringComparison.OrdinalIgnoreCase);
					_settingsRepo.Update(s => s.Mode = modeAll ? TtsModes.Everything : TtsModes.Command);
					await Reply(settings, cfg, new() { ["mode"] = modeAll ? "all" : "command" }).ConfigureAwait(true);
					break;

				case "enable":
					_settingsRepo.Update(s => s.Enabled = true);
					await Reply(settings, cfg).ConfigureAwait(true);
					break;

				case "disable":
					_settingsRepo.Update(s => s.Enabled = false);
					await Reply(settings, cfg).ConfigureAwait(true);
					break;

				case "events":
					if (args.Length == 0)
					{
						break;
					}

					bool eventsOn = args[0].Equals("on", StringComparison.OrdinalIgnoreCase);
					_settingsRepo.Update(s => s.EventsEnabled = eventsOn);
					await Reply(settings, cfg, new() { ["state"] = eventsOn ? "enabled" : "disabled" }).ConfigureAwait(true);
					break;

				case "ignore":
					if (args.Length < 2)
					{
						break;
					}

					bool ignoreAdd = args[0].Equals("add", StringComparison.OrdinalIgnoreCase);
					await _userService.SetIgnoredAsync(args[1], ignoreAdd).ConfigureAwait(true);
					await Reply(settings, cfg, new() { ["user"] = args[1], ["action"] = ignoreAdd ? "added to" : "removed from" }).ConfigureAwait(true);
					break;

				case "ignored":
					List<UserRecord> ignored = _userRepo.GetIgnored();
					await Reply(settings, cfg, new()
					{
						["users"] = ignored.Count == 0 ? "none" : string.Join(", ", ignored.Select(u => u.Username)),
						["count"] = ignored.Count.ToString(CultureInfo.CurrentCulture),
					}).ConfigureAwait(true);
					break;

				case "reg":
					if (args.Length < 2)
					{
						break;
					}

					bool regAdd = args[0].Equals("add", StringComparison.OrdinalIgnoreCase);
					await _userService.SetRegularAsync(args[1], regAdd).ConfigureAwait(true);
					await Reply(settings, cfg, new() { ["user"] = args[1], ["action"] = regAdd ? "added as" : "removed as" }).ConfigureAwait(true);
					break;

				case "random_reset":
					string resetUser = args.Length > 0 ? args[0] : username;
					await _userService.ResetRandomVoiceAsync(resetUser).ConfigureAwait(true);
					await Reply(settings, cfg, new() { ["user"] = resetUser }).ConfigureAwait(true);
					break;

				case "set_nickname":
					if (args.Length < 2)
					{
						break;
					}

					await _userService.SetNicknameAsync(args[0], args[1]).ConfigureAwait(true);
					await Reply(settings, cfg, new() { ["user"] = args[0], ["value"] = args[1] }).ConfigureAwait(true);
					break;

				case "set_sticky":
					if (args.Length == 0)
					{
						break;
					}

					bool stickyOn = args[0].Equals("on", StringComparison.OrdinalIgnoreCase);
					_settingsRepo.Update(s => s.StickyRandomVoice = stickyOn);
					await Reply(settings, cfg, new() { ["state"] = stickyOn ? "enabled" : "disabled" }).ConfigureAwait(true);
					break;

				case "assign_last":
					if (args.Length == 0)
					{
						break;
					}

					(string? lastVoiceId, string? lastEngineId) = _queue.LastUsedVoice;
					if (!string.IsNullOrEmpty(lastVoiceId))
					{
						await _userService.AssignLastVoiceAsync(args[0], lastVoiceId, lastEngineId).ConfigureAwait(true);
						await Reply(settings, cfg, new() { ["user"] = args[0] }).ConfigureAwait(true);
					}
					break;

				case "status":
					await Reply(settings, cfg, new()
					{
						["enabled"] = settings.Enabled ? "enabled" : "disabled",
						["mode"] = settings.Mode,
						["queue"] = _queue.Count.ToString(CultureInfo.CurrentCulture),
					}).ConfigureAwait(true);
					break;

				case "voices":
					IReadOnlyList<(string EngineId, VoiceInfo Voice)> voices = await _voicePool.GetAllAsync().ConfigureAwait(true);
					string summary = voices.Count == 0
						? "none"
						: string.Join(", ", voices.GroupBy(v => v.EngineId).Select(g => $"{_engineRegistry.GetDisplayName(g.Key)}: {g.Count()}"));
					await Reply(settings, cfg, new() { ["count"] = voices.Count.ToString(CultureInfo.CurrentCulture), ["summary"] = summary }).ConfigureAwait(true);
					break;

				case "commands":
					List<CustomCommand> cmds = [.. _customCommandRepo.GetAll().Where(c => c.Enabled)];
					await Reply(settings, cfg, new()
					{
						["list"] = cmds.Count == 0 ? "none" : string.Join(", ", cmds.Select(c => c.Trigger)),
					}).ConfigureAwait(true);
					break;

				case "about":
					await Reply(settings, cfg, new() { ["instance"] = settings.InstanceName }).ConfigureAwait(true);
					break;

				default:
					break;
			}
		}
	}
}
