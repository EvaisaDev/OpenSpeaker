using System.Text.RegularExpressions;
using OpenSpeaker.Data;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
namespace OpenSpeaker.Processing.Text
{
	internal sealed partial class MessageSanitizer(
		EmoteStripper emoteStripper,
		SettingsRepository settingsRepo,
		RegexReplacementRepository regexRepo,
		IAppLogger? logger = null)
	{
		[GeneratedRegex(@"https?://\S+|www\.\S+", RegexOptions.IgnoreCase)]
		private static partial Regex UrlRegex();
		[GeneratedRegex(@"vswmk\d+q", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
		private static partial Regex VoiceSwitchPlaceholderRegex();
		private readonly EmoteStripper _emoteStripper = emoteStripper;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly RegexReplacementRepository _regexRepo = regexRepo;
		private readonly IAppLogger? _logger = logger;

		public bool IsIgnoredPrefix(string message)
		{
			AppSettings settings = _settingsRepo.GetSettings();
			return PrefixChecker.StartsWithIgnoredPrefix(message, settings.IgnoredPrefixes);
		}

		public string Sanitize(string message, bool applyFilters = true, IReadOnlyList<string>? messageEmotes = null, IReadOnlyList<string>? messageCheermotes = null)
		{
			AppSettings settings = _settingsRepo.GetSettings();
			_logger?.Info($"SANITIZE :: Input='{message}'");

			string afterEmote = _emoteStripper.Strip(
				message,
				settings.StripTwitchEmotes,
				settings.StripBttvEmotes,
				settings.StripFfzEmotes,
				settings.StripSevenTvEmotes,
				settings.StripCheermotes,
				settings.StripTwemoji,
				settings.AllowFirstEmote,
				settings.AllowedEmotes.Count > 0 ? settings.AllowedEmotes : null,
				messageEmotes,
				messageCheermotes);
			if (afterEmote != message)
			{
				_logger?.Info($"SANITIZE :: AfterEmoteStrip='{afterEmote}'");
			}

			message = afterEmote;

			if (settings.UrlFilterMode == "Block" && UrlRegex().IsMatch(message))
			{
				_logger?.Info("SANITIZE :: Dropped - URL block");
				return string.Empty;
			}
			if (settings.UrlFilterMode == "Strip")
			{
				string afterUrl = UrlRegex().Replace(message, string.Empty);
				if (afterUrl != message)
				{
					_logger?.Info($"SANITIZE :: AfterUrlStrip='{afterUrl}'");
				}

				message = afterUrl;
			}

			if (applyFilters)
			{
				List<RegexReplacement> filters = _regexRepo.GetAll();
				foreach (RegexReplacement? f in filters.Where(x => x.Enabled).OrderBy(x => x.Order))
				{
					string before = message;
					message = RegexReplacer.ApplySingle(message, f);
					if (message != before)
					{
						_logger?.Info($"SANITIZE :: Replacement '{f.Pattern}' → '{f.Replacement}' changed message to '{message}'");
					}

					if (string.IsNullOrEmpty(message))
					{
						_logger?.Info($"SANITIZE :: Dropped - replacement '{f.Pattern}' emptied message");
						return string.Empty;
					}
				}
			}

			if (settings.MaxWords > 0)
			{
				string afterWords = TruncateWords(message, settings.MaxWords, settings.WordLimitSymbolsAsSpaces, settings.WordLimitSymbols);
				if (afterWords != message)
				{
					_logger?.Info($"SANITIZE :: AfterWordLimit({settings.MaxWords})='{afterWords}'");
				}

				message = afterWords;
			}
			if (settings.MaxChars > 0 && message.Length > settings.MaxChars)
			{
				_logger?.Info($"SANITIZE :: AfterCharLimit({settings.MaxChars})");
				message = message[..SafeCharCut(message, settings.MaxChars)];
			}

			return message.Trim();
		}

		private static int SafeCharCut(string message, int maxChars)
		{
			foreach (Match m in VoiceSwitchPlaceholderRegex().Matches(message))
			{
				if (m.Index < maxChars && m.Index + m.Length > maxChars)
				{
					return m.Index;
				}
			}

			return maxChars;
		}

		private static string TruncateWords(string text, int maxWords, bool symbolsAsSpaces, string symbols)
		{
			List<char> separators = [' '];
			if (symbolsAsSpaces && !string.IsNullOrEmpty(symbols))
			{
				separators.AddRange(symbols.Where(c => !char.IsWhiteSpace(c)));
			}

			string[] words = text.Split(separators.ToArray(), StringSplitOptions.RemoveEmptyEntries);
			return string.Join(" ", words.Take(maxWords));
		}
	}
}
