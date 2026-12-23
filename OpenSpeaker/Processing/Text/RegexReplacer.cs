using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text.RegularExpressions;
using OpenSpeaker.Models;
namespace OpenSpeaker.Processing.Text
{
	internal static class RegexReplacer
	{
		private static readonly ConcurrentDictionary<string, Regex> _compiled = new();

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static Regex? GetRegex(string pattern)
		{
			try { return _compiled.GetOrAdd(pattern, p => new Regex(p, RegexOptions.IgnoreCase | RegexOptions.Compiled, TimeSpan.FromSeconds(1))); }
			catch { return null; }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public static string ApplySingle(string message, RegexReplacement r)
		{
			if (string.IsNullOrEmpty(r.Pattern))
			{
				return message;
			}

			string mode = string.IsNullOrEmpty(r.Mode) ? "Replace" : r.Mode;

			if (mode == "Skip")
			{
				bool skip;
				if (r.IsRegex)
				{
					Regex? rx = GetRegex(r.Pattern);
					if (rx == null)
					{
						return message;
					}

					try { skip = rx.IsMatch(message); }
					catch { return message; }
				}
				else if (r.WholeWord)
				{
					Regex? rx = GetRegex($@"\b{Regex.Escape(r.Pattern)}\b");
					if (rx == null)
					{
						return message;
					}

					try { skip = rx.IsMatch(message); }
					catch { return message; }
				}
				else
				{
					skip = message.Contains(r.Pattern, StringComparison.OrdinalIgnoreCase);
				}
				return skip ? string.Empty : message;
			}
			else
			{
				if (r.IsRegex)
				{
					Regex? rx = GetRegex(r.Pattern);
					if (rx == null)
					{
						return message;
					}

					try { return rx.Replace(message, r.Replacement); }
					catch { return message; }
				}
				else if (r.WholeWord)
				{
					Regex? rx = GetRegex($@"\b{Regex.Escape(r.Pattern)}\b");
					if (rx == null)
					{
						return message;
					}

					try { return rx.Replace(message, r.Replacement); }
					catch { return message; }
				}
				else
				{
					return message.Replace(r.Pattern, r.Replacement, StringComparison.OrdinalIgnoreCase);
				}
			}
		}
	}
}
