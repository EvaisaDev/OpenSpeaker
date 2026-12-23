using System.Text.RegularExpressions;
using OpenSpeaker.Data;
using OpenSpeaker.Models;
namespace OpenSpeaker.Processing.Text
{
	internal sealed class WordDictionaryApplier(WordDictionaryRepository repo)
	{
		private readonly WordDictionaryRepository _repo = repo;

		public string Apply(string text, string? aliasName)
		{
			return Apply(text, aliasName, _repo.GetAll());
		}

		public static string Apply(string text, string? aliasName, IEnumerable<WordDictionaryEntry> entries)
		{
			Dictionary<string, string> map = BuildReplacementMap(aliasName, entries);
			Regex? regex = BuildMatchRegex(map);
			return regex == null || string.IsNullOrEmpty(text) ? text : regex.Replace(text, m => map[m.Value]);
		}

		private static Regex? BuildMatchRegex(Dictionary<string, string> map)
		{
			if (map.Count == 0)
			{
				return null;
			}

			string pattern = string.Join("|", map.Keys
				.OrderByDescending(k => k.Length)
				.Select(Regex.Escape));
			return new Regex($@"(?<!\w)(?:{pattern})(?!\w)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		}

		private static Dictionary<string, string> BuildReplacementMap(string? aliasName, IEnumerable<WordDictionaryEntry> entries)
		{
			Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
			List<WordDictionaryEntry> active = [.. entries.Where(e => e.Enabled && !string.IsNullOrEmpty(e.Word) && !string.IsNullOrWhiteSpace(e.Replacement))];

			foreach (WordDictionaryEntry? e in active.Where(e => e.IsGlobal))
			{
				map[e.Word] = e.Replacement;
			}

			if (!string.IsNullOrWhiteSpace(aliasName))
			{
				foreach (WordDictionaryEntry? e in active.Where(e => !e.IsGlobal && string.Equals(e.AliasName.Trim(), aliasName.Trim(), StringComparison.OrdinalIgnoreCase)))
				{
					map[e.Word] = e.Replacement;
				}
			}

			return map;
		}
	}
}
