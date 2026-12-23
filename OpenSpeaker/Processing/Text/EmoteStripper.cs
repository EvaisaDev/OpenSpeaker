using System.Text.RegularExpressions;
namespace OpenSpeaker.Processing.Text
{
	internal sealed partial class EmoteStripper
	{
		private HashSet<string> _twitchEmotes = [];
		private HashSet<string> _bttvEmotes = [];
		private HashSet<string> _ffzEmotes = [];
		private HashSet<string> _sevenTvEmotes = [];
		[GeneratedRegex(@"\b[A-Za-z]+\d+\b")]
		private static partial Regex CheermotePattern();
		[GeneratedRegex(@"[\uD800-\uDFFF]")]
		private static partial Regex TwemojiPattern();

		public void SetTwitchEmotes(IEnumerable<string> emotes)
		{
			_twitchEmotes = [.. emotes];
		}

		public void SetBttvEmotes(IEnumerable<string> emotes)
		{
			_bttvEmotes = [.. emotes];
		}

		public void SetFfzEmotes(IEnumerable<string> emotes)
		{
			_ffzEmotes = [.. emotes];
		}

		public void SetSevenTvEmotes(IEnumerable<string> emotes)
		{
			_sevenTvEmotes = [.. emotes];
		}

		public IReadOnlyList<(string Word, string? EmoteSource)> DebugStrip(string message)
		{
			return [.. message.Split(' ').Select<string, (string Word, string? EmoteSource)>(word =>
			{
				if (_twitchEmotes.Contains(word))
				{
					return (word, "Twitch");
				}

				if (_bttvEmotes.Contains(word))
				{
					return (word, "BTTV");
				}

				if (_ffzEmotes.Contains(word))
				{
					return (word, "FFZ");
				}

				if (_sevenTvEmotes.Contains(word))
				{
					return (word, "7TV");
				}

				if (CheermotePattern().IsMatch(word))
				{
					return (word, "Cheermote");
				}

				return (word, null);
			})];
		}

		public string Strip(string message, bool stripTwitch, bool stripBttv, bool stripFfz, bool stripSevenTv, bool stripCheermotes, bool stripTwemoji, bool allowFirst, ICollection<string>? allowedEmotes = null, IReadOnlyList<string>? messageEmotes = null, IReadOnlyList<string>? messageCheermotes = null)
		{
			HashSet<string>? messageEmoteSet = messageEmotes is { Count: > 0 } ? [.. messageEmotes] : null;
			HashSet<string>? messageCheermoteSet = messageCheermotes is { Count: > 0 } ? [.. messageCheermotes] : null;
			string[] words = message.Split(' ');
			List<string> result = [];
			bool foundFirst = false;

			foreach (string word in words)
			{
				bool isEmote = false;

				if (allowedEmotes != null && allowedEmotes.Contains(word)) { result.Add(word); continue; }

				if (stripTwitch && (_twitchEmotes.Contains(word) || messageEmoteSet?.Contains(word) == true))
				{
					isEmote = true;
				}

				if (!isEmote && stripBttv && _bttvEmotes.Contains(word))
				{
					isEmote = true;
				}

				if (!isEmote && stripFfz && _ffzEmotes.Contains(word))
				{
					isEmote = true;
				}

				if (!isEmote && stripSevenTv && _sevenTvEmotes.Contains(word))
				{
					isEmote = true;
				}

				if (!isEmote && stripCheermotes && messageCheermoteSet != null)
				{
					isEmote = messageCheermoteSet.Contains(word);
				}

				if (isEmote && allowFirst && !foundFirst)
				{
					foundFirst = true;
					result.Add(word);
					continue;
				}

				if (!isEmote)
				{
					result.Add(word);
				}
			}

			string stripped = string.Join(" ", result);

			if (stripTwemoji)
			{
				stripped = TwemojiPattern().Replace(stripped, string.Empty);
			}

			return stripped.Trim();
		}
	}
}
