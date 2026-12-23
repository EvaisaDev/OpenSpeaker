using System.Diagnostics.CodeAnalysis;
using OpenSpeaker.Data;
using OpenSpeaker.Models;
using OpenSpeaker.Services;
using OpenSpeaker.Presentation.Dialogs;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class UpdateViewModel : BaseViewModel
	{
		private static bool _promptShown;

		private string _versionText = "";
		public string VersionText { get => _versionText; set => SetField(ref _versionText, value); }

		private bool _isUpdateAvailable;
		public bool IsUpdateAvailable { get => _isUpdateAvailable; set => SetField(ref _isUpdateAvailable, value); }

		private string _updateButtonText = "";
		public string UpdateButtonText { get => _updateButtonText; set => SetField(ref _updateButtonText, value); }

		private UpdateService.UpdateInfo? _info;
		private readonly IDialogService _dialogs;
		private readonly SettingsRepository? _settingsRepo;

		public AsyncRelayCommand UpdateCommand { get; }

		public UpdateViewModel(SettingsRepository? settingsRepo = null, IDialogService? dialogs = null)
		{
			_settingsRepo = settingsRepo;
			_dialogs = dialogs ?? new DialogService();
			VersionText = "v" + UpdateService.CurrentVersion;
			UpdateCommand = new AsyncRelayCommand(ApplyAsync, () => IsUpdateAvailable);
		}

		public async Task InitializeAsync()
		{
			await ShowPostUpdateChangelogAsync().ConfigureAwait(true);

			UpdateService.UpdateInfo info = await UpdateService.CheckAsync().ConfigureAwait(true);
			_info = info;
			if (!info.IsAvailable)
			{
				return;
			}

			IsUpdateAvailable = true;
			UpdateButtonText = $"Update to v{info.LatestVersion}";

			if (_promptShown)
			{
				return;
			}

			_promptShown = true;

			if (_dialogs.Confirm(
					$"A new version of OpenSpeaker is available.\n\nCurrent: v{info.CurrentVersion}\nLatest: v{info.LatestVersion}\n\nUpdate now? The app will download the new version and restart.",
					"Update Available"))
			{
				await ApplyAsync().ConfigureAwait(true);
			}
		}

		private async Task ShowPostUpdateChangelogAsync()
		{
			if (_settingsRepo == null)
			{
				return;
			}

			AppSettings settings = _settingsRepo.GetSettings();
			string current = UpdateService.CurrentVersion;
			string lastSeen = settings.LastSeenVersion;

			if (string.IsNullOrEmpty(lastSeen))
			{
				settings.LastSeenVersion = current;
				_settingsRepo.SaveSettings(settings);
				return;
			}

			if (lastSeen == current)
			{
				return;
			}

			string? notes = await UpdateService.GetReleaseNotesAsync(current).ConfigureAwait(true);
			if (!string.IsNullOrWhiteSpace(notes))
			{
				_dialogs.ShowChangelog(current, notes);
			}

			settings.LastSeenVersion = current;
			_settingsRepo.SaveSettings(settings);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task ApplyAsync()
		{
			if (_info is not { IsAvailable: true })
			{
				return;
			}

			try
			{
				await UpdateService.ApplyAsync(_info).ConfigureAwait(true);
			}
			catch (Exception ex)
			{
				_dialogs.ShowError($"Update failed:\n\n{ex.Message}", "Update");
			}
		}
	}
}
