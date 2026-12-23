using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Windows.Input;
namespace OpenSpeaker.Infrastructure.Input
{
	internal static class KeyNameMap
	{
		private static readonly ConcurrentDictionary<string, KeyChord> ChordCache = new(StringComparer.OrdinalIgnoreCase);

		public static KeyChord ResolveChord(string? spec)
		{
			return string.IsNullOrWhiteSpace(spec) ? KeyChord.Empty : ChordCache.GetOrAdd(spec.Trim(), BuildChord);
		}

		private static KeyChord BuildChord(string spec)
		{
			List<int[]> groups = [];
			foreach (string token in SplitChord(spec))
			{
				int[] vks = Resolve(token);
				if (vks.Length == 0)
				{
					return KeyChord.Empty;
				}

				if (groups.Any(g => g.SequenceEqual(vks)))
				{
					continue;
				}

				groups.Add(vks);
			}
			return groups.Count == 0 ? KeyChord.Empty : new KeyChord([.. groups]);
		}

		private static IEnumerable<string> SplitChord(string spec)
		{
			string[] tokens = spec.Split('+');
			for (int i = 0; i < tokens.Length; i++)
			{
				string token = tokens[i].Trim();
				if (token.Length > 0)
				{
					yield return token;
					continue;
				}
				if (i + 1 < tokens.Length && tokens[i + 1].Trim().Length == 0)
				{
					i++;
					yield return "OemPlus";
				}
			}
		}

		[SuppressMessage("Globalization", "CA1308", Justification = "Key names are matched against lowercase literals.")]
		public static int[] Resolve(string? name)
		{
			if (string.IsNullOrWhiteSpace(name))
			{
				return [];
			}

			name = name.Trim();
			switch (name.ToLowerInvariant())
			{
				case "ctrl":
				case "control": return [0xA2, 0xA3];
				case "shift": return [0xA0, 0xA1];
				case "alt": return [0xA4, 0xA5];
				case "win":
				case "super":
				case "meta": return [0x5B, 0x5C];
				case "lctrl":
				case "leftctrl": return [0xA2];
				case "rctrl":
				case "rightctrl": return [0xA3];
				case "lshift":
				case "leftshift": return [0xA0];
				case "rshift":
				case "rightshift": return [0xA1];
				case "lalt":
				case "leftalt": return [0xA4];
				case "ralt":
				case "rightalt": return [0xA5];
				case "plus": return [0xBB];
				default: break;
			}

			if (name.Length == 1 && name[0] >= '0' && name[0] <= '9')
			{
				return [KeyInterop.VirtualKeyFromKey(Key.D0 + (name[0] - '0'))];
			}

			if (int.TryParse(name, out _))
			{
				return [];
			}

			if (Enum.TryParse<Key>(name, true, out Key key) && key != Key.None)
			{
				int vk = KeyInterop.VirtualKeyFromKey(key);
				if (vk != 0)
				{
					return [vk];
				}
			}
			return [];
		}

		[SuppressMessage("Style", "IDE0072", Justification = "Key has hundreds of members; the discard arm covers them.")]
		public static string Display(Key key)
		{
			return key switch
			{
				Key.LeftCtrl or Key.RightCtrl => "Ctrl",
				Key.LeftShift or Key.RightShift => "Shift",
				Key.LeftAlt or Key.RightAlt => "Alt",
				Key.LWin or Key.RWin => "Win",
				Key.OemPlus => "Plus",
				>= Key.D0 and <= Key.D9 => ((char)('0' + (key - Key.D0))).ToString(),
				_ => key.ToString()
			};
		}
	}
}
