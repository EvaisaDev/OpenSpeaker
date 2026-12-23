using System.Globalization;
using OpenSpeaker.Integrations.Twitch;
using OpenSpeaker.Presentation.Views;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class AccountsViewModel : BaseViewModel
	{
		private readonly TwitchAuthService _twitchAuth;
		private ITwitchService? _twitchService;

		public bool IsTwitchConnected => _twitchAuth.HasValidAccount();
		public bool IsTwitchDisconnected => !IsTwitchConnected;
		public string TwitchLogin => _twitchAuth.GetDisplayName() ?? _twitchAuth.GetLogin() ?? string.Empty;
		public string TwitchBroadcasterType => CapFirst(_twitchAuth.GetBroadcasterType() ?? string.Empty);
		public string? TwitchAvatarUrl => _twitchAuth.GetProfileImageUrl() is { Length: > 0 } s ? s : null;
		public string ChatClientStatus => _twitchService?.IsChatConnected == true ? "Disconnect" : "Connect";
		public string EventSubStatus => _twitchService?.IsConnected == true ? "Disconnect" : "Connect";

		// Optional secondary bot account, used only to send command replies in chat.
		public bool IsBotConnected => _twitchAuth.HasBotAccount();
		public bool IsBotDisconnected => !IsBotConnected;
		public string BotLogin => _twitchAuth.GetBotDisplayName() ?? _twitchAuth.GetBotLogin() ?? string.Empty;
		public string? BotAvatarUrl => _twitchAuth.GetBotProfileImageUrl() is { Length: > 0 } s ? s : null;

		public AsyncRelayCommand TwitchConnectCommand { get; }
		public RelayCommand TwitchLogoutCommand { get; }
		public AsyncRelayCommand ChatClientToggleCommand { get; }
		public AsyncRelayCommand EventSubToggleCommand { get; }
		public AsyncRelayCommand BotConnectCommand { get; }
		public RelayCommand BotLogoutCommand { get; }

		public AccountsViewModel(TwitchAuthService twitchAuth)
		{
			_twitchAuth = twitchAuth;

			TwitchConnectCommand = new AsyncRelayCommand(ConnectTwitchAsync, () => !IsTwitchConnected);
			TwitchLogoutCommand = new RelayCommand(LogoutTwitch, () => IsTwitchConnected);
			ChatClientToggleCommand = new AsyncRelayCommand(ToggleChatClientAsync);
			EventSubToggleCommand = new AsyncRelayCommand(ToggleEventSubAsync);
			BotConnectCommand = new AsyncRelayCommand(ConnectBotAsync, () => IsTwitchConnected && !IsBotConnected);
			BotLogoutCommand = new RelayCommand(LogoutBot, () => IsBotConnected);
			_twitchAuth.AccountsChanged += (_, _) => System.Windows.Application.Current?.Dispatcher.InvokeAsync(() =>
			{
				NotifyTwitchChanged();
				NotifyBotChanged();
				System.Windows.Input.CommandManager.InvalidateRequerySuggested();
			});
		}

		public void SetTwitchService(ITwitchService service)
		{
			_twitchService = service;
		}

		private async Task ConnectTwitchAsync()
		{
			TwitchAuthWindow window = new(_twitchAuth);
			_ = window.ShowDialog();
			NotifyTwitchChanged();
			if (IsTwitchConnected && _twitchService != null && !_twitchService.IsChatConnected)
			{
				await _twitchService.ConnectAsync().ConfigureAwait(true);
				OnPropertyChanged(nameof(ChatClientStatus));
				OnPropertyChanged(nameof(EventSubStatus));
			}
		}

		private void LogoutTwitch()
		{
			_twitchAuth.ClearAccount();
			NotifyTwitchChanged();
		}

		private async Task ToggleChatClientAsync()
		{
			if (_twitchService == null)
			{
				return;
			}

			if (_twitchService.IsChatConnected)
			{
				await _twitchService.DisconnectAsync().ConfigureAwait(true);
			}
			else
			{
				await _twitchService.ConnectAsync().ConfigureAwait(true);
			}

			OnPropertyChanged(nameof(ChatClientStatus));
			OnPropertyChanged(nameof(EventSubStatus));
		}

		private async Task ToggleEventSubAsync()
		{
			if (_twitchService == null)
			{
				return;
			}

			if (_twitchService.IsConnected)
			{
				await _twitchService.DisconnectAsync().ConfigureAwait(true);
			}
			else
			{
				await _twitchService.ConnectAsync().ConfigureAwait(true);
			}

			OnPropertyChanged(nameof(EventSubStatus));
			OnPropertyChanged(nameof(ChatClientStatus));
		}

		private async Task ConnectBotAsync()
		{
			TwitchAuthWindow window = new(_twitchAuth, isBot: true);
			_ = window.ShowDialog();
			NotifyBotChanged();
			await Task.CompletedTask.ConfigureAwait(true);
		}

		private void LogoutBot()
		{
			_twitchAuth.ClearBotAccount();
			NotifyBotChanged();
		}

		private void NotifyBotChanged()
		{
			OnPropertyChanged(nameof(IsBotConnected));
			OnPropertyChanged(nameof(IsBotDisconnected));
			OnPropertyChanged(nameof(BotLogin));
			OnPropertyChanged(nameof(BotAvatarUrl));
		}

		private void NotifyTwitchChanged()
		{
			OnPropertyChanged(nameof(IsTwitchConnected));
			OnPropertyChanged(nameof(IsTwitchDisconnected));
			OnPropertyChanged(nameof(TwitchLogin));
			OnPropertyChanged(nameof(TwitchBroadcasterType));
			OnPropertyChanged(nameof(TwitchAvatarUrl));
		}

		private static string CapFirst(string s)
		{
			return string.IsNullOrEmpty(s) ? s : char.ToUpper(s[0], CultureInfo.CurrentCulture) + s[1..];
		}
	}
}
