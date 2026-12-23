using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text.Json;
using OpenSpeaker.Models;
namespace OpenSpeaker.Services
{
	internal sealed class ProfileService(string dataDir)
	{
		private static readonly JsonSerializerOptions JsonOpts = new() { WriteIndented = true };

		private readonly string _dataDir = dataDir;
		private readonly string _manifestPath = Path.Combine(dataDir, "profiles.json");

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public ProfileManifest Load()
		{
			if (!File.Exists(_manifestPath))
			{
				return new ProfileManifest();
			}

			try { return JsonSerializer.Deserialize<ProfileManifest>(File.ReadAllText(_manifestPath)) ?? new ProfileManifest(); }
			catch
			{
				TryBackupCorruptManifest();
				return new ProfileManifest();
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private void TryBackupCorruptManifest()
		{
			try
			{
				if (!File.Exists(_manifestPath))
				{
					return;
				}

				string backup = _manifestPath + ".corrupt-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.CurrentCulture);
				File.Copy(_manifestPath, backup, overwrite: true);
			}
			catch { }
		}

		public void Save(ProfileManifest manifest)
		{
			File.WriteAllText(_manifestPath, JsonSerializer.Serialize(manifest, JsonOpts));
		}

		public string GetDbPath(string profileName)
		{
			return profileName == "Default"
				? Path.Combine(_dataDir, "openspeaker.db")
				: Path.Combine(_dataDir, "profile_" + Sanitize(profileName) + ".db");
		}

		public void SetActive(string name)
		{
			ProfileManifest m = Load(); m.ActiveProfile = name; Save(m);
		}

		public bool AddProfile(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
			{
				return false;
			}

			ProfileManifest m = Load();
			if (m.Profiles.Contains(name))
			{
				return false;
			}

			m.Profiles.Add(name);
			Save(m);
			return true;
		}

		private static string Sanitize(string name)
		{
			return new string([.. name.Where(c => char.IsLetterOrDigit(c) || c == '_')]);
		}
	}
}
