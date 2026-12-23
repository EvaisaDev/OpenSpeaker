using OpenSpeaker.Data;
using OpenSpeaker.Models;
using OpenSpeaker.Integrations.Twitch;
using OpenSpeaker.Infrastructure.Logging;
namespace OpenSpeaker.Processing.Chat
{
	internal sealed class WordDictionaryCommandHandler(WordDictionaryRepository wordDictionary, SettingsRepository settingsRepo, ITwitchService twitch) : IChatCommandHandler
	{
		private const string Prefix = "!ttsdict";

		private readonly WordDictionaryRepository _wordDictionary = wordDictionary;
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly ITwitchService _twitch = twitch;

		public async Task<bool> HandleAsync(string twitchId, string username, List<string> roles, string rawMessage)
		{
			if (!rawMessage.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase))
			{
				return false;
			}

			string rest = rawMessage[Prefix.Length..].Trim();
			if (rest.Length == 0)
			{
				return true;
			}

			if (!IsAllowed(roles))
			{
				return true;
			}

			string[] parts = rest.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
			if (parts.Length < 2)
			{
				return true;
			}

			string scope = parts[0];
			string action = parts[1];
			string argsText = parts.Length > 2 ? parts[2].Trim() : string.Empty;
			string aliasName = scope.Equals("global", StringComparison.OrdinalIgnoreCase) ? string.Empty : scope;

			if (action.Equals("add", StringComparison.OrdinalIgnoreCase))
			{
				await HandleAdd(aliasName, argsText).ConfigureAwait(true);
			}
			else if (action.Equals("remove", StringComparison.OrdinalIgnoreCase))
			{
				await HandleRemove(aliasName, argsText).ConfigureAwait(true);
			}

			return true;
		}

		private static bool IsAllowed(List<string> roles)
		{
			return roles.Contains(UserRoles.Broadcaster) || roles.Contains(UserRoles.Moderator);
		}

		private async Task HandleAdd(string aliasName, string argsText)
		{
			string[] parts = argsText.Split("->", 2, StringSplitOptions.None);
			if (parts.Length < 2)
			{
				return;
			}

			string word = parts[0].Trim();
			string replacement = parts[1].Trim();
			if (word.Length == 0 || replacement.Length == 0)
			{
				return;
			}

			WordDictionaryEntry? existing = _wordDictionary.GetAll().FirstOrDefault(e =>
				e.AliasName.Equals(aliasName, StringComparison.OrdinalIgnoreCase) &&
				e.Word.Equals(word, StringComparison.OrdinalIgnoreCase));

			if (existing != null)
			{
				existing.Replacement = replacement;
				_wordDictionary.Upsert(existing);
			}
			else
			{
				_wordDictionary.Insert(new WordDictionaryEntry { Word = word, Replacement = replacement, AliasName = aliasName });
			}

			await Reply($"Added \"{word}\" -> \"{replacement}\" ({(string.IsNullOrEmpty(aliasName) ? "global" : aliasName)}).").ConfigureAwait(true);
		}

		private async Task HandleRemove(string aliasName, string word)
		{
			word = word.Trim();
			if (word.Length == 0)
			{
				return;
			}

			WordDictionaryEntry? existing = _wordDictionary.GetAll().FirstOrDefault(e =>
				e.AliasName.Equals(aliasName, StringComparison.OrdinalIgnoreCase) &&
				e.Word.Equals(word, StringComparison.OrdinalIgnoreCase));

			if (existing == null)
			{
				await Reply($"No entry found for \"{word}\" ({(string.IsNullOrEmpty(aliasName) ? "global" : aliasName)}).").ConfigureAwait(true);
				return;
			}

			_wordDictionary.Delete(existing.Id);
			await Reply($"Removed \"{word}\" ({(string.IsNullOrEmpty(aliasName) ? "global" : aliasName)}).").ConfigureAwait(true);
		}

		private Task Reply(string text)
		{
			if (!_settingsRepo.GetSettings().SilenceCommandOutput)
			{
				_twitch.SendChatMessageAsync(text).Forget(null, "Chat reply");
			}

			return Task.CompletedTask;
		}
	}
}
