using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Windows;
namespace OpenSpeaker.Localization
{
	internal static class LocalizationService
	{
		private static string _current = string.Empty;

		private static readonly Dictionary<string, string> BuiltInLanguages = new()
		{
			["English"] = "en",
		};

		public static string LocalizationDirectory =>
			Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Localization");

		public static IEnumerable<string> AvailableLanguages
		{
			get
			{
				List<string> names = [.. BuiltInLanguages.Keys];
				if (Directory.Exists(LocalizationDirectory))
				{
					foreach (string file in Directory.EnumerateFiles(LocalizationDirectory, "*.xaml"))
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

		public static void Load(string languageName)
		{
			if (languageName == _current)
			{
				return;
			}

			ResourceDictionary? dict = TryLoadExternal(languageName) ?? TryLoadBuiltIn(languageName);
			if (dict == null)
			{
				languageName = "English";
				dict = TryLoadExternal(languageName) ?? TryLoadBuiltIn(languageName);
			}
			if (dict == null)
			{
				return;
			}

			Collection<ResourceDictionary> dicts = Application.Current.Resources.MergedDictionaries;
			ResourceDictionary? existing = dicts.FirstOrDefault(d =>
				d.Source?.OriginalString.Contains("/Localization/", StringComparison.Ordinal) == true);
			if (existing != null)
			{
				_ = dicts.Remove(existing);
			}

			dicts.Add(dict);
			_current = languageName;
		}

		public static string CurrentLanguageName()
		{
			return _current.Length == 0 ? "English" : _current;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static ResourceDictionary? TryLoadExternal(string name)
		{
			string path = Path.Combine(LocalizationDirectory, name + ".xaml");
			if (!File.Exists(path))
			{
				return null;
			}

			try { return new ResourceDictionary { Source = new Uri(path, UriKind.Absolute) }; }
			catch { return null; }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static ResourceDictionary? TryLoadBuiltIn(string name)
		{
			if (!BuiltInLanguages.TryGetValue(name, out string? code))
			{
				return null;
			}

			try
			{
				Uri source = new(
					$"pack://application:,,,/OpenSpeaker;component/Localization/{code}.xaml",
					UriKind.Absolute);
				return new ResourceDictionary { Source = source };
			}
			catch { return null; }
		}
	}
}
