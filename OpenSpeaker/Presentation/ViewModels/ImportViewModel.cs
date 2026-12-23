using System.Diagnostics.CodeAnalysis;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Integrations.Import;
using OpenSpeaker.Presentation.Views;
using OpenSpeaker.Presentation.Dialogs;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class ImportViewModel : BaseViewModel
	{
		private readonly SpeakerBotImporter _importer;
		private readonly ExtensionManager _extensions;
		private readonly IDialogService _dialogs;
		public Action? OnComplete { get; set; }

		private string _folderPath = string.Empty;
		public string FolderPath { get => _folderPath; set => SetField(ref _folderPath, value); }

		public RelayCommand BrowseFolderCommand { get; }
		public AsyncRelayCommand ImportCommand { get; }

		public ImportViewModel(SpeakerBotImporter importer, ExtensionManager extensions, IDialogService? dialogs = null)
		{
			_importer = importer;
			_extensions = extensions;
			_dialogs = dialogs ?? new DialogService();
			BrowseFolderCommand = new RelayCommand(BrowseFolder);
			ImportCommand = new AsyncRelayCommand(RunImport, () => !string.IsNullOrWhiteSpace(FolderPath));
		}

		private void BrowseFolder()
		{
			string? path = _dialogs.PickFolder("Select your Speaker.bot install folder");
			if (path != null)
			{
				FolderPath = path;
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task RunImport()
		{
			ImportProgressViewModel vm = new();
			ImportProgressWindow window = new() { DataContext = vm, Owner = Application.Current.MainWindow };

			Progress<string> stageProgress = new(vm.AdvanceStage);
			Progress<string> detailProgress = new(vm.AddDetail);
			window.Show();

			try
			{
				MigrationData migration = _extensions.CollectMigrationData();
				ImportResult result = await Task.Run(() => _importer.Import(FolderPath, stageProgress, detailProgress, migration)).ConfigureAwait(true);

				foreach (string w in result.Warnings)
				{
					vm.AddWarning(w);
				}

				string authStr = result.AuthImported ? "yes" : "no";
				vm.SetComplete($"Users: {result.UsersImported}  |  Aliases: {result.AliasesImported}  |  Events: {result.EventsImported}  |  Rewards: {result.RewardsImported}  |  Engines: {result.EnginesImported}  |  Auth: {authStr}");
				OnComplete?.Invoke();
			}
			catch (Exception ex)
			{
				vm.SetError(ex.Message);
			}
		}
	}
}
