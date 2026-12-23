using System.Collections.ObjectModel;
using OpenSpeaker.Data;
using OpenSpeaker.Models;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class UsersViewModel : BaseViewModel
	{
		private readonly UserRepository _repo;
		private readonly VoiceAliasRepository _aliasRepo;
		private static readonly TimeSpan PresenceWindow = TimeSpan.FromHours(1);
		private static readonly TimeSpan ActivityRefreshDelay = TimeSpan.FromSeconds(2);
		private volatile bool _activityDirty;
		private int _activityRefreshRunning;

		public Action? ActivityRefreshed { get; set; }

		private bool _hideNotPresent = true;
		public bool HideNotPresent
		{
			get => _hideNotPresent;
			set { _ = SetField(ref _hideNotPresent, value); Refresh(); }
		}

		private List<UserRecord> _allUsers = [];
		private List<UserRecord> _allUsersUnfiltered = [];
		public IReadOnlyList<UserRecord> AllUsers => _allUsersUnfiltered;
		private List<string> _allAliasNames = [];
		public ObservableCollection<UserRecord> Users { get; } = [];
		public ObservableCollection<string> AliasNames { get; } = [];

		private List<string> _filteredAliasNames = [];
		public List<string> FilteredAliasNames
		{
			get => _filteredAliasNames;
			private set { _filteredAliasNames = value; OnPropertyChanged(); }
		}

		private string _aliasFilter = string.Empty;
		public string AliasFilter
		{
			get => _aliasFilter;
			set { _ = SetField(ref _aliasFilter, value); ApplyAliasFilter(); }
		}

		private string _userFilter = string.Empty;
		public string UserFilter
		{
			get => _userFilter;
			set { _ = SetField(ref _userFilter, value); ApplyFilter(); }
		}

		private UserRecord? _selectedUser;
		public UserRecord? SelectedUser
		{
			get => _selectedUser;
			set { _ = SetField(ref _selectedUser, value); OnPropertyChanged(nameof(HasSelectedUser)); }
		}

		public bool HasSelectedUser => _selectedUser != null;

		public RelayCommand SaveUserCommand { get; }

		public UsersViewModel(UserRepository repo, VoiceAliasRepository aliasRepo)
		{
			_repo = repo;
			_aliasRepo = aliasRepo;
			SaveUserCommand = new RelayCommand(SaveUser, () => SelectedUser != null);
			RefreshAliases();
			Refresh();
		}

		public void RefreshAliases()
		{
			AliasNames.Clear();
			AliasNames.Add("<None>");
			foreach (VoiceAlias a in _aliasRepo.GetAllSorted())
			{
				AliasNames.Add(a.Name);
			}

			_allAliasNames = [.. AliasNames];
			ApplyAliasFilter();
		}

		private void ApplyAliasFilter()
		{
			FilteredAliasNames = string.IsNullOrEmpty(_aliasFilter)
				? _allAliasNames
				: [.. _allAliasNames.Where(n => n.Contains(_aliasFilter, StringComparison.OrdinalIgnoreCase))];
		}

		public void Refresh()
		{
			ApplyUsers(LoadUsers());
		}

		private List<UserRecord> LoadUsers()
		{
			return [.. _repo.GetAll().OrderBy(u => u.Username)];
		}

		private void ApplyUsers(List<UserRecord> users)
		{
			DateTime cutoff = DateTime.Now - PresenceWindow;
			_allUsersUnfiltered = users;
			_allUsers = _allUsersUnfiltered;
			if (_hideNotPresent)
			{
				_allUsers = [.. _allUsers.Where(u => u.LastActive >= cutoff)];
			}

			ApplyFilter();
		}

		private void ApplyFilter()
		{
			UserRecord? selected = _selectedUser;
			string? selectedId = selected?.TwitchId;
			IEnumerable<UserRecord> filtered = string.IsNullOrEmpty(_userFilter)
				? _allUsers
				: _allUsers.Where(u =>
					(u.Username ?? "").Contains(_userFilter, StringComparison.OrdinalIgnoreCase) ||
					(u.Nickname ?? "").Contains(_userFilter, StringComparison.OrdinalIgnoreCase));
			Users.Clear();
			foreach (UserRecord? u in filtered)
			{
				Users.Add(u);
			}

			if (selectedId == null)
			{
				return;
			}

			UserRecord? fresh = Users.FirstOrDefault(u => u.TwitchId == selectedId);
			if (fresh == null || selected == null) { SelectedUser = fresh; return; }

			selected.LastActive = fresh.LastActive;
			selected.PastVoices = fresh.PastVoices;
			Users[Users.IndexOf(fresh)] = selected;
			SelectedUser = selected;
		}

		public void OnChatMessage()
		{
			_activityDirty = true;
			if (Interlocked.Exchange(ref _activityRefreshRunning, 1) == 0)
			{
				_ = Task.Run(RefreshFromActivityAsync);
			}
		}

		private async Task RefreshFromActivityAsync()
		{
			try
			{
				while (_activityDirty)
				{
					await Task.Delay(ActivityRefreshDelay).ConfigureAwait(false);
					_activityDirty = false;
					List<UserRecord> users = LoadUsers();
					if (Application.Current is not { } app)
					{
						return;
					}

					await app.Dispatcher.InvokeAsync(() =>
					{
						ApplyUsers(users);
						ActivityRefreshed?.Invoke();
					}, System.Windows.Threading.DispatcherPriority.Background);
				}
			}
			finally
			{
				_ = Interlocked.Exchange(ref _activityRefreshRunning, 0);
			}
		}

		private void SaveUser()
		{
			if (_selectedUser == null)
			{
				return;
			}

			_repo.Upsert(_selectedUser);
		}
	}
}
