using System.Text.RegularExpressions;
namespace OpenSpeaker.Processing.Text
{
	internal static partial class VariableSubstitutor
	{
		[GeneratedRegex(@"%(\w+)%")]
		private static partial Regex Placeholder();

		public static string Substitute(string template, Dictionary<string, string> variables)
		{
			Dictionary<string, string> lookup = new(variables, StringComparer.OrdinalIgnoreCase);
			return Placeholder().Replace(template, m =>
				lookup.TryGetValue(m.Groups[1].Value, out string? value) ? value : m.Value);
		}
	}
}
