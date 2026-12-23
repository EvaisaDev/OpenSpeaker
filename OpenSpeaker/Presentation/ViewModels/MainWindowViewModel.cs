using OpenSpeaker.Core;
using OpenSpeaker.Integrations.Import;
using OpenSpeaker.Models;
using OpenSpeaker.Integrations.Sync;
using OpenSpeaker.Presentation.Views;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class MainWindowViewModel : BaseViewModel, IDisposable
	{
		private readonly AppBootstrapper _boot;

		public EventLogViewModel EventLog { get; }
		public ProcessingViewModel Processing { get; }
		public UsersViewModel Users { get; }
		public EventsViewModel Events { get; }
		public CustomCommandsViewModel CustomCommands { get; }
		public BuiltInCommandsViewModel BuiltInCommands { get; }
		public ChannelRewardsViewModel ChannelRewards { get; }
		public QueueStatusViewModel QueueStatus { get; }
		public GeneralSettingsViewModel GeneralSettings { get; }
		public AccountsViewModel Accounts { get; }
		public VoiceGateViewModel VoiceGate { get; }
		public SpeechEnginesViewModel SpeechEngines { get; }
		public IgnoredVoicesViewModel IgnoredVoices { get; }
		public SpeakingOptionsViewModel SpeakingOptions { get; }
		public ReplacementViewModel Replacement { get; }
		public VoiceSwitchViewModel VoiceSwitches { get; }
		public WordDictionaryViewModel WordDictionary { get; }
		public VoiceAliasListViewModel VoiceAliases { get; }
		public WebSocketServerViewModel WebSocketServer { get; }
		public EventsWebSocketServerViewModel EventsWebSocketServer { get; }
		public UdpServerViewModel UdpServer { get; }
		public CustomApiViewModel CustomApis { get; }
		public ExtensionsViewModel Extensions { get; }
		public ImportViewModel Import { get; }
		public ProfileViewModel Profile { get; }
		public UpdateViewModel Update { get; }

		private bool _isEnabled;
		public bool IsEnabled
		{
			get => _isEnabled;
			set
			{
				_ = SetField(ref _isEnabled, value);
				_boot.Orchestrator.SetEnabled(value);
			}
		}

		private string? _updateNotice;
		public string? UpdateNotice { get => _updateNotice; set => SetField(ref _updateNotice, value); }

		public AsyncRelayCommand SilenceTtsCommand { get; }
		public AsyncRelayCommand GenericSpeakCommand { get; }
		public RelayCommand SyncCommand { get; }
		public Func<string, SyncInstanceInfo, Func<string, bool>, Task>? OnSyncApply { get; set; }

		public MainWindowViewModel(AppBootstrapper boot, ProfileViewModel profile)
		{
			_boot = boot;
			Profile = profile;

			AppSettings settings = boot.SettingsRepo.GetSettings();
			_isEnabled = settings.Enabled;

			EventLog = new EventLogViewModel(boot.Logger);
			Processing = new ProcessingViewModel(boot.Queue);
			Users = new UsersViewModel(boot.UserRepo, boot.AliasRepo);
			Events = new EventsViewModel(boot.EventConfigRepo, boot.SettingsRepo, boot.AliasRepo);
			CustomCommands = new CustomCommandsViewModel(boot.CustomCommandRepo, boot.AliasRepo);
			BuiltInCommands = new BuiltInCommandsViewModel(boot.SettingsRepo);
			ChannelRewards = new ChannelRewardsViewModel(boot.ChannelRewardRepo, boot.TwitchAuth, boot.AliasRepo);
			QueueStatus = new QueueStatusViewModel(boot.Queue);
			GeneralSettings = new GeneralSettingsViewModel(boot.SettingsRepo, boot.DeviceEnumerator, boot.AliasRepo);
			Accounts = new AccountsViewModel(boot.TwitchAuth);
			Accounts.SetTwitchService(boot.Twitch);
			VoiceGate = new VoiceGateViewModel(boot.VoiceGate, boot.Database);
			SpeechEngines = new SpeechEnginesViewModel(boot.Database, boot.EngineRegistry, boot.VoicePool, boot.Extensions, boot.AliasRepo);
			IgnoredVoices = new IgnoredVoicesViewModel(boot.Database, boot.VoicePool);
			SpeakingOptions = new SpeakingOptionsViewModel(boot.SettingsRepo, boot.EmoteCache, boot.Twitch, boot.AliasRepo);
			Replacement = new ReplacementViewModel(boot.RegexReplacementRepo);
			VoiceSwitches = new VoiceSwitchViewModel(boot.VoiceSwitchRepo, boot.AliasRepo, () => Users.AllUsers);
			WordDictionary = new WordDictionaryViewModel(boot.WordDictionaryRepo, boot.AliasRepo, boot.Resolver, boot.SettingsRepo);
			VoiceAliases = new VoiceAliasListViewModel(boot.AliasRepo, boot.EngineRegistry, boot.VoicePool, boot.DeviceEnumerator, boot.UserRepo, () => Users.AllUsers, boot.Logger)
			{
				OnAliasesChanged = () =>
				{
					if (SpeechEngines.SelectedEngine != null)
					{
						SpeechEngines.RefreshEngineAliases(SpeechEngines.SelectedEngine);
					}

					VoiceSwitches.RefreshAliases();
					WordDictionary.RefreshAliases();
				}
			};
			WebSocketServer = new WebSocketServerViewModel(boot.WsServer, boot.SettingsRepo);
			EventsWebSocketServer = new EventsWebSocketServerViewModel(boot.EventsWsServer, boot.SettingsRepo);
			UdpServer = new UdpServerViewModel(boot.UdpServer, boot.SettingsRepo);
			CustomApis = new CustomApiViewModel(boot.Database, boot.EngineRegistry);
			Extensions = new ExtensionsViewModel(boot.Extensions, boot.EngineRegistry, boot.VoicePool);

			SpeakerBotImporter importer = new(boot.SettingsRepo, boot.AliasRepo, boot.EventConfigRepo, boot.ChannelRewardRepo, boot.Database, boot.EngineRegistry, boot.Logger);
			Import = new ImportViewModel(importer, boot.Extensions)
			{
				OnComplete = () =>
				{
					boot.SettingsRepo.Invalidate();
					boot.CustomCommandRepo.Invalidate();
					boot.RegexReplacementRepo.Invalidate();
					boot.VoiceSwitchRepo.Invalidate();
					boot.WordDictionaryRepo.Invalidate();
					Users.Refresh();
					VoiceAliases.Refresh();
					SpeechEngines.Refresh();
					Events.Refresh();
					ChannelRewards.Refresh();
					CustomCommands.Refresh();
					BuiltInCommands.Refresh();
					Replacement.Refresh();
					VoiceSwitches.Refresh();
					WordDictionary.Refresh();
					IgnoredVoices.Refresh();
					GeneralSettings.Refresh();
					SpeakingOptions.Refresh();
					WebSocketServer.Refresh();
					EventsWebSocketServer.Refresh();
					UdpServer.Refresh();
				}
			};

			Users.ActivityRefreshed = VoiceSwitches.SyncUsers;
			boot.Twitch.ChatMessage += (_, e) =>
			{
				Users.OnChatMessage();
				VoiceAliases.NotifyUserActivity(e.UserId);
			};

			SilenceTtsCommand = new AsyncRelayCommand(SilenceTtsAsync);
			GenericSpeakCommand = new AsyncRelayCommand(GenericSpeakAsync);
			SyncCommand = new RelayCommand(OpenSync);

			Update = new UpdateViewModel(boot.SettingsRepo);
			_ = Update.InitializeAsync();
		}

		private Task SilenceTtsAsync()
		{
			_boot.Queue.Stop();
			_boot.Queue.Clear();
			return Task.CompletedTask;
		}

		private async Task GenericSpeakAsync()
		{
			GenericSpeakerViewModel vm = new(_boot.EngineRegistry, _boot.VoicePool, _boot.SettingsRepo, _boot.Logger);
			GenericSpeakerWindow window = new(vm)
			{
				Owner = Application.Current.MainWindow
			};
			window.Show();
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private void OpenSync()
		{
			SyncViewModel vm = new(_boot.NetworkSync) { OnApply = OnSyncApply };
			SyncWindow window = new(vm) { Owner = Application.Current.MainWindow };
			_ = window.ShowDialog();
		}

		public void Dispose()
		{
			VoiceGate.Dispose();
			VoiceAliases.Dispose();
		}
	}
}
