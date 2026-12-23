using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Net.Http;
using System.Reflection;
using Newtonsoft.Json.Linq;
using OpenSpeaker.Infrastructure.Http;
namespace OpenSpeaker.Services
{
	internal static class UpdateService
	{
		private const string Repo = "EvaisaDev/OpenSpeaker";
		private const string GitHubClientName = "github";
		private const string MinisignPublicKey = "RWT2qXcQDsFygHAMIjrWoNbRnmG4XoFe9dl6t27cpmfxrkp27Dkz9WB3";

		internal sealed record UpdateInfo(
			bool IsAvailable,
			string CurrentVersion,
			string LatestVersion,
			string? DownloadUrl,
			string? AssetName,
			string ReleaseUrl,
			string? SignatureUrl = null);

		public static string CurrentVersion
		{
			get
			{
				string? info = Assembly.GetExecutingAssembly()
					.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
				if (string.IsNullOrWhiteSpace(info))
				{
					info = Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "0.0.0";
				}

				int plus = info.IndexOf('+', StringComparison.Ordinal);
				if (plus >= 0)
				{
					info = info[..plus];
				}

				return info;
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public static async Task<UpdateInfo> CheckAsync()
		{
			string current = CurrentVersion;
			try
			{
				HttpClient client = HttpClientFactory.GetClient(GitHubClientName);
				using HttpRequestMessage req = new(HttpMethod.Get,
					$"https://api.github.com/repos/{Repo}/releases/latest");
				req.Headers.Add("Accept", "application/vnd.github+json");
				using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(true);
				if (!resp.IsSuccessStatusCode)
				{
					return new UpdateInfo(false, current, current, null, null, "");
				}

				string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
				JObject release = JObject.Parse(json);
				string tag = (string?)release["tag_name"] ?? "";
				string latest = tag.TrimStart('v', 'V');
				string releaseUrl = (string?)release["html_url"] ?? "";

				string keyword = IsStandaloneInstall() ? "standalone" : "portable";
				string? url = null, assetName = null;
				if (release["assets"] is JArray assets)
				{
					foreach (JToken a in assets)
					{
						string name = (string?)a["name"] ?? "";
						if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase) &&
							name.Contains(keyword, StringComparison.OrdinalIgnoreCase))
						{
							url = (string?)a["browser_download_url"];
							assetName = name;
							break;
						}
					}
					if (url == null)
					{
						foreach (JToken a in assets)
						{
							string name = (string?)a["name"] ?? "";
							if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
							{
								url = (string?)a["browser_download_url"];
								assetName = name;
								break;
							}
						}
					}
				}

				string? sigUrl = null;
				if (assetName != null && release["assets"] is JArray sigAssets)
				{
					string sigName = assetName + ".minisig";
					foreach (JToken a in sigAssets)
					{
						if (string.Equals((string?)a["name"], sigName, StringComparison.OrdinalIgnoreCase))
						{
							sigUrl = (string?)a["browser_download_url"];
							break;
						}
					}
				}

				bool available = url != null && IsNewer(latest, current);
				return new UpdateInfo(available, current, latest, url, assetName, releaseUrl, sigUrl);
			}
			catch
			{
				return new UpdateInfo(false, current, current, null, null, "");
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public static async Task<string?> GetReleaseNotesAsync(string version)
		{
			try
			{
				HttpClient client = HttpClientFactory.GetClient(GitHubClientName);
				foreach (string? tag in new[] { version, "v" + version })
				{
					using HttpRequestMessage req = new(HttpMethod.Get,
						$"https://api.github.com/repos/{Repo}/releases/tags/{tag}");
					req.Headers.Add("Accept", "application/vnd.github+json");
					using HttpResponseMessage resp = await client.SendAsync(req).ConfigureAwait(true);
					if (!resp.IsSuccessStatusCode)
					{
						continue;
					}

					string json = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
					JObject release = JObject.Parse(json);
					return ExtractChangelog((string?)release["body"]);
				}
				return null;
			}
			catch
			{
				return null;
			}
		}

		private static string? ExtractChangelog(string? body)
		{
			if (string.IsNullOrWhiteSpace(body))
			{
				return null;
			}

			int idx = body.IndexOf("## Changelog", StringComparison.OrdinalIgnoreCase);
			return (idx >= 0 ? body[idx..] : body).Trim();
		}

		public static async Task ApplyAsync(UpdateInfo info)
		{
			if (info.DownloadUrl == null)
			{
				return;
			}

			string root = Path.Combine(Path.GetTempPath(), "OpenSpeaker_update");
			string staging = Path.Combine(root, "staging");
			string zipPath = Path.Combine(root, "update.zip");
			if (Directory.Exists(root))
			{
				Directory.Delete(root, true);
			}

			_ = Directory.CreateDirectory(staging);

			HttpClient client = HttpClientFactory.GetClient(GitHubClientName);
			using (HttpResponseMessage resp = await client.GetAsync(new Uri(info.DownloadUrl, UriKind.RelativeOrAbsolute), HttpCompletionOption.ResponseHeadersRead).ConfigureAwait(true))
			{
				_ = resp.EnsureSuccessStatusCode();
				FileStream fs = File.Create(zipPath);
				await using (fs.ConfigureAwait(true))
				{
					await resp.Content.CopyToAsync(fs).ConfigureAwait(true);
				}
			}

			await VerifySignatureAsync(client, info, zipPath).ConfigureAwait(true);

			ZipFile.ExtractToDirectory(zipPath, staging, true);

			string scriptPath = Path.Combine(root, "apply_update.ps1");
			await File.WriteAllTextAsync(scriptPath, UpdaterScript).ConfigureAwait(true);

			string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "OpenSpeaker.exe");
			string dest = AppContext.BaseDirectory.TrimEnd('\\', '/');

			ProcessStartInfo psi = new()
			{
				FileName = "powershell.exe",
				UseShellExecute = false,
				CreateNoWindow = true,
				WindowStyle = ProcessWindowStyle.Hidden,
			};
			psi.ArgumentList.Add("-ExecutionPolicy");
			psi.ArgumentList.Add("Bypass");
			psi.ArgumentList.Add("-NoProfile");
			psi.ArgumentList.Add("-WindowStyle");
			psi.ArgumentList.Add("Hidden");
			psi.ArgumentList.Add("-File");
			psi.ArgumentList.Add(scriptPath);
			psi.ArgumentList.Add("-ProcessId");
			psi.ArgumentList.Add(Environment.ProcessId.ToString(CultureInfo.CurrentCulture));
			psi.ArgumentList.Add("-Source");
			psi.ArgumentList.Add(staging);
			psi.ArgumentList.Add("-Dest");
			psi.ArgumentList.Add(dest);
			psi.ArgumentList.Add("-Exe");
			psi.ArgumentList.Add(exe);
			_ = Process.Start(psi);

			Application.Current.Shutdown();
		}

		private static async Task VerifySignatureAsync(HttpClient client, UpdateInfo info, string zipPath)
		{
			if (string.IsNullOrWhiteSpace(MinisignPublicKey))
			{
				return;
			}

			if (info.SignatureUrl == null)
			{
				throw new InvalidOperationException("This update is not signed. Refusing to install for safety.");
			}

			string sigContent;
			using (HttpResponseMessage resp = await client.GetAsync(new Uri(info.SignatureUrl, UriKind.RelativeOrAbsolute)).ConfigureAwait(true))
			{
				_ = resp.EnsureSuccessStatusCode();
				sigContent = await resp.Content.ReadAsStringAsync().ConfigureAwait(true);
			}

			if (!Minisign.VerifyFile(zipPath, sigContent, MinisignPublicKey))
			{
				throw new InvalidOperationException("Update signature verification failed. The download may be corrupted or tampered with.");
			}
		}

		private static bool IsStandaloneInstall()
		{
			return File.Exists(Path.Combine(AppContext.BaseDirectory, "wpfgfx_cor3.dll"));
		}

		private static bool IsNewer(string latest, string current)
		{
			return TryParseVersion(latest, out Version? l) && TryParseVersion(current, out Version? c) && l > c;
		}

		private static bool TryParseVersion(string value, out Version version)
		{
			version = new Version(0, 0);
			if (string.IsNullOrWhiteSpace(value))
			{
				return false;
			}

			string core = value.Split('-', '+')[0].Trim();
			if (!core.Contains('.', StringComparison.Ordinal))
			{
				core += ".0";
			}

			return Version.TryParse(core, out version!);
		}

		private const string UpdaterScript =
			"param([int]$ProcessId,[string]$Source,[string]$Dest,[string]$Exe)\n" +
			"try { Wait-Process -Id $ProcessId -Timeout 120 -ErrorAction SilentlyContinue } catch {}\n" +
			"Start-Sleep -Milliseconds 800\n" +
			"robocopy $Source $Dest /E /R:3 /W:1 /NFL /NDL /NJH /NJS /NC /NS | Out-Null\n" +
			"Start-Process -FilePath $Exe -WorkingDirectory $Dest\n" +
			"Remove-Item -LiteralPath $Source -Recurse -Force -ErrorAction SilentlyContinue\n";
	}
}
