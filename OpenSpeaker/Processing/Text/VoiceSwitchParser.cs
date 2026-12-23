using System.Text.RegularExpressions;
using OpenSpeaker.Data;
using OpenSpeaker.Models;
namespace OpenSpeaker.Processing.Text
{
	internal sealed record VoiceSwitchSegment(string? AliasName, string Text);

	internal sealed partial class VoiceSwitchParser(VoiceSwitchRepository repo)
	{
		private readonly VoiceSwitchRepository _repo = repo;

		public List<VoiceSwitchSegment> Split(string text, string? username)
		{
			return Split(text, username, _repo.GetAll());
		}

		public static List<VoiceSwitchSegment> Split(string text, string? username, IEnumerable<VoiceSwitch> switches)
		{
			Dictionary<string, string> markers = BuildMarkerMap(username, switches);
			Regex? regex = BuildMarkerRegex(markers);
			if (regex == null || string.IsNullOrEmpty(text))
			{
				return [new(null, text)];
			}

			List<VoiceSwitchSegment> segments = [];
			string? currentAlias = null;
			int pos = 0;
			foreach (Match m in regex.Matches(text))
			{
				AddSegment(segments, currentAlias, text[pos..m.Index]);
				currentAlias = markers[m.Value];
				pos = m.Index + m.Length;
			}
			AddSegment(segments, currentAlias, text[pos..]);
			if (segments.Count == 0 && pos == 0)
			{
				segments.Add(new VoiceSwitchSegment(null, text));
			}

			return segments;
		}

		public bool StartsWithMarker(string text, string? username)
		{
			string trimmed = text.TrimStart();
			return BuildMarkerMap(username, _repo.GetAll()).Keys
				.Any(k => trimmed.StartsWith(k, StringComparison.OrdinalIgnoreCase));
		}

		[GeneratedRegex(@"vswmk(\d+)q", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
		private static partial Regex PlaceholderRegex();

		public string ProtectMarkers(string text, string? username, out List<string> protectedMarkers)
		{
			List<string> found = [];
			protectedMarkers = found;
			Regex? regex = BuildMarkerRegex(BuildMarkerMap(username, _repo.GetAll()));
			return regex == null || string.IsNullOrEmpty(text)
				? text
				: regex.Replace(text, m =>
			{
				found.Add(m.Value);
				return $" vswmk{found.Count - 1}q ";
			});
		}

		public static string RestoreMarkers(string text, IReadOnlyList<string> protectedMarkers)
		{
			return protectedMarkers.Count == 0
				? text
				: PlaceholderRegex().Replace(text, m =>
				int.TryParse(m.Groups[1].Value, out int i) && i < protectedMarkers.Count ? protectedMarkers[i] : string.Empty);
		}

		private static Regex? BuildMarkerRegex(Dictionary<string, string> markers)
		{
			if (markers.Count == 0)
			{
				return null;
			}

			string pattern = string.Join("|", markers.Keys
				.OrderByDescending(k => k.Length)
				.Select(Regex.Escape));
			return new Regex(pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
		}

		private static Dictionary<string, string> BuildMarkerMap(string? username, IEnumerable<VoiceSwitch> switches)
		{
			Dictionary<string, string> map = new(StringComparer.OrdinalIgnoreCase);
			List<VoiceSwitch> active = [.. switches.Where(s => s.Enabled && !string.IsNullOrEmpty(s.Marker) && !string.IsNullOrWhiteSpace(s.AliasName))];

			foreach (VoiceSwitch? s in active.Where(s => s.IsGlobal))
			{
				map[s.Marker] = s.AliasName;
			}

			if (!string.IsNullOrWhiteSpace(username))
			{
				foreach (VoiceSwitch? s in active.Where(s => !s.IsGlobal && string.Equals(s.Username.Trim(), username.Trim(), StringComparison.OrdinalIgnoreCase)))
				{
					map[s.Marker] = s.AliasName;
				}
			}

			return map;
		}

		private static void AddSegment(List<VoiceSwitchSegment> segments, string? alias, string text)
		{
			string trimmed = text.Trim();
			if (!trimmed.Any(char.IsLetterOrDigit))
			{
				return;
			}

			if (segments.Count > 0 && segments[^1].AliasName == alias)
			{
				segments[^1] = segments[^1] with { Text = segments[^1].Text + " " + trimmed };
			}
			else
			{
				segments.Add(new VoiceSwitchSegment(alias, trimmed));
			}
		}
	}
}
