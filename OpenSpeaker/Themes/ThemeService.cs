using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
namespace OpenSpeaker.Themes
{
	internal static class ThemeService
	{
		private static string _current = string.Empty;

		private static readonly string[] BuiltInThemes = ["Dark", "Light"];

		public static string ThemesDirectory =>
			Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Themes");

		public static IEnumerable<string> AvailableThemes
		{
			get
			{
				List<string> names = [.. BuiltInThemes];
				if (Directory.Exists(ThemesDirectory))
				{
					foreach (string file in Directory.EnumerateFiles(ThemesDirectory, "*.xaml"))
					{
						string name = Path.GetFileNameWithoutExtension(file);
						if (!names.Any(n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase)))
						{
							names.Add(name);
						}
					}
				}
				return names;
			}
		}

		public static void Apply(string theme)
		{
			if (theme == _current)
			{
				return;
			}

			ResourceDictionary? dict = TryLoadExternal(theme) ?? TryLoadBuiltIn(theme);
			if (dict == null)
			{
				theme = "Dark";
				dict = TryLoadExternal(theme) ?? TryLoadBuiltIn(theme);
			}
			if (dict == null)
			{
				return;
			}

			Collection<ResourceDictionary> dicts = Application.Current.Resources.MergedDictionaries;
			ResourceDictionary? existing = dicts.FirstOrDefault(d =>
				d.Source?.OriginalString.Contains("/Themes/", StringComparison.Ordinal) == true);
			if (existing != null)
			{
				_ = dicts.Remove(existing);
			}

			dicts.Add(dict);
			_current = theme;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static ResourceDictionary? TryLoadExternal(string theme)
		{
			string path = Path.Combine(ThemesDirectory, theme + ".xaml");
			if (!File.Exists(path))
			{
				return null;
			}

			try { return new ResourceDictionary { Source = new Uri(path, UriKind.Absolute) }; }
			catch { return null; }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static ResourceDictionary? TryLoadBuiltIn(string theme)
		{
			if (!BuiltInThemes.Any(t => string.Equals(t, theme, StringComparison.OrdinalIgnoreCase)))
			{
				return null;
			}

			try
			{
				Uri source = new(
					$"pack://application:,,,/OpenSpeaker;component/Themes/{theme}Theme.xaml",
					UriKind.Absolute);
				return new ResourceDictionary { Source = source };
			}
			catch { return null; }
		}
	}
}
