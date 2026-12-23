using System.Text.RegularExpressions;
namespace OpenSpeaker.Infrastructure.Extensions
{
	internal static partial class StringExtensions
	{
		[GeneratedRegex(@"\s+")]
		private static partial Regex WhitespaceRegex();

		public static string TruncateTo(this string s, int maxLength)
		{
			return s.Length <= maxLength ? s : s[..maxLength];
		}

		public static string ToSsmlEscaped(this string s)
		{
			return s.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("'", "&apos;", StringComparison.Ordinal);
		}

		public static bool IsNullOrEmpty(this string? s)
		{
			return string.IsNullOrEmpty(s);
		}

		public static string RemoveExcessWhitespace(this string s)
		{
			return WhitespaceRegex().Replace(s.Trim(), " ");
		}
	}
}
