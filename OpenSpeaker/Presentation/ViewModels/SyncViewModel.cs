using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using OpenSpeaker.Integrations.Sync;
using OpenSpeaker.Presentation.Dialogs;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class SyncViewModel : BaseViewModel
	{
		private static readonly TimeSpan DiscoveryTimeout = TimeSpan.FromSeconds(3);

		private readonly NetworkSyncService _sync;
		private readonly IDialogService _dialogs;

		public Func<string, SyncInstanceInfo, Func<string, bool>, Task>? OnApply { get; set; }
		public Action? RequestClose { get; set; }

		public ObservableCollection<SyncInstanceInfo> Instances { get; } = [];
		public ObservableCollection<SyncCategoryOption> Categories { get; } = [];

		private SyncInstanceInfo? _selectedInstance;
		public SyncInstanceInfo? SelectedInstance
		{
			get => _selectedInstance;
			set { _ = SetField(ref _selectedInstance, value); OnPropertyChanged(nameof(HasSelection)); }
		}

		public bool HasSelection => SelectedInstance != null;
		public bool HasCategorySelection => Categories.Any(c => c.IsSelected);

		private bool _isBusy;
		public bool IsBusy
		{
			get => _isBusy;
			set { _ = SetField(ref _isBusy, value); OnPropertyChanged(nameof(IsIdle)); }
		}

		public bool IsIdle => !IsBusy;

		private string _statusText = string.Empty;
		public string StatusText { get => _statusText; set => SetField(ref _statusText, value); }

		public AsyncRelayCommand RefreshCommand { get; }
		public AsyncRelayCommand SyncCommand { get; }
		public RelayCommand CancelCommand { get; }
		public RelayCommand SelectAllCommand { get; }
		public RelayCommand SelectNoneCommand { get; }

		public SyncViewModel(NetworkSyncService sync, IDialogService? dialogs = null)
		{
			_sync = sync;
			_dialogs = dialogs ?? new DialogService();
			foreach (SyncCategory cat in SyncCategory.All)
			{
				Categories.Add(new SyncCategoryOption(cat, Loc(cat.LabelKey)));
			}

			RefreshCommand = new AsyncRelayCommand(RefreshAsync, () => !IsBusy);
			SyncCommand = new AsyncRelayCommand(PullAsync, () => !IsBusy && HasSelection && HasCategorySelection);
			CancelCommand = new RelayCommand(() => RequestClose?.Invoke(), () => !IsBusy);
			SelectAllCommand = new RelayCommand(() => SetAllCategories(true), () => !IsBusy);
			SelectNoneCommand = new RelayCommand(() => SetAllCategories(false), () => !IsBusy);
		}

		private void SetAllCategories(bool selected)
		{
			foreach (SyncCategoryOption c in Categories)
			{
				c.IsSelected = selected;
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		[SuppressMessage("Performance", "CA1863", Justification = "Format strings are localized and can change at runtime.")]
		public async Task RefreshAsync()
		{
			IsBusy = true;
			StatusText = Loc("Sync.Searching");
			try
			{
				List<SyncInstanceInfo> found = await _sync.DiscoverAsync(DiscoveryTimeout).ConfigureAwait(true);
				string? previous = SelectedInstance?.SessionToken;
				Instances.Clear();
				foreach (SyncInstanceInfo i in found)
				{
					Instances.Add(i);
				}

				SelectedInstance = Instances.FirstOrDefault(i => i.SessionToken == previous);
				StatusText = Instances.Count == 0
					? Loc("Sync.NoneFound")
					: string.Format(CultureInfo.CurrentCulture, Loc("Sync.FoundCount"), Instances.Count);
			}
			catch (Exception ex)
			{
				StatusText = ex.Message;
			}
			finally
			{
				IsBusy = false;
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		[SuppressMessage("Performance", "CA1863", Justification = "Format strings are localized and can change at runtime.")]
		private async Task PullAsync()
		{
			SyncInstanceInfo? target = SelectedInstance;
			if (target == null || OnApply == null)
			{
				return;
			}

			List<string> selectedKeys = [.. Categories.Where(c => c.IsSelected).Select(c => c.Category.Key)];
			if (selectedKeys.Count == 0)
			{
				return;
			}

			Func<string, bool> filter = SyncCategory.BuildFilter(selectedKeys);
			string selectedLabels = string.Join(", ", Categories.Where(c => c.IsSelected).Select(c => c.Label));

			string confirm = string.Format(CultureInfo.CurrentCulture, Loc("Sync.ConfirmMessage"), target.InstanceName, target.Endpoint, selectedLabels);
			if (!_dialogs.Confirm(confirm, Loc("Sync.Title")))
			{
				return;
			}

			IsBusy = true;
			StatusText = string.Format(CultureInfo.CurrentCulture, Loc("Sync.Pulling"), target.InstanceName);
			bool succeeded = false;
			try
			{
				Progress<long> progress = new(bytes => StatusText = string.Format(CultureInfo.CurrentCulture, Loc("Sync.Receiving"), bytes / 1024));
				string json = await NetworkSyncService.PullAsync(target, progress).ConfigureAwait(true);
				StatusText = Loc("Sync.Applying");
				await OnApply(json, target, filter).ConfigureAwait(true);
				succeeded = true;
			}
			catch (Exception ex)
			{
				StatusText = ex.Message;
				_dialogs.ShowError(string.Format(CultureInfo.CurrentCulture, Loc("Sync.Failed"), ex.Message), Loc("Sync.Title"));
			}
			finally
			{
				IsBusy = false;
			}

			if (!succeeded)
			{
				return;
			}

			RequestClose?.Invoke();
			_dialogs.ShowInfo(string.Format(CultureInfo.CurrentCulture, Loc("Sync.Done"), target.InstanceName), Loc("Sync.Title"));
		}

		private static string Loc(string key)
		{
			return Application.Current?.TryFindResource(key) as string ?? key;
		}
	}

	internal sealed class SyncCategoryOption(SyncCategory category, string label) : BaseViewModel
	{
		public SyncCategory Category { get; } = category;
		public string Label { get; } = label;

		private bool _isSelected = true;
		public bool IsSelected { get => _isSelected; set => SetField(ref _isSelected, value); }
	}
}
