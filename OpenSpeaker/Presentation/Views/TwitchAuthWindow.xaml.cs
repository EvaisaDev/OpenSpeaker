using System.Diagnostics.CodeAnalysis;
using System.Diagnostics;
using System.Windows;
using OpenSpeaker.Integrations.Twitch;
namespace OpenSpeaker.Presentation.Views
{
	[SuppressMessage("Design", "CA1001", Justification = "The token source is cancelled on close and may still be observed by pending continuations.")]
	internal sealed partial class TwitchAuthWindow : Window
	{
		private readonly TwitchAuthService _auth;
		private readonly bool _isBot;
		private readonly CancellationTokenSource _cts = new();
		private string _authUrl = string.Empty;

		public TwitchAuthWindow(TwitchAuthService auth, bool isBot = false)
		{
			InitializeComponent();
			_auth = auth;
			_isBot = isBot;
			Loaded += OnLoaded;
			Closed += OnClosed;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async void OnLoaded(object sender, RoutedEventArgs e)
		{
			if (_isBot)
			{
				HeaderText.Text = "Log in with your bot account.";
				HintText.Text = "Make sure your browser is logged into the bot account, not your main account. A private window can help.";
			}

			try
			{
				TwitchDeviceCode code = await TwitchAuthService.StartDeviceLoginAsync(_isBot, _cts.Token).ConfigureAwait(true);
				_authUrl = code.VerificationUri;
				CodeText.Text = code.UserCode;
				CodeText.Visibility = Visibility.Visible;
				CopyLinkButton.Visibility = Visibility.Visible;

				StatusText.Text = TryOpenBrowser(_authUrl, out string? browserError)
					? "Approve the login in your browser. Check that the code matches the one above."
					: $"Could not open your browser ({browserError}). Copy the login link below and open it manually.";

				_ = await _auth.CompleteDeviceLoginAsync(code, _isBot, _cts.Token).ConfigureAwait(true);
				Close();
			}
			catch (OperationCanceledException) { }
			catch (Exception ex) { StatusText.Text = $"Error: {ex.Message}"; }
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static bool TryOpenBrowser(string url, out string error)
		{
			error = string.Empty;
			try
			{
				_ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
				return true;
			}
			catch (Exception ex) { error = ex.Message; }

			try
			{
				_ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{url}\"") { UseShellExecute = true });
				return true;
			}
			catch { }

			try
			{
				_ = Process.Start(new ProcessStartInfo("cmd.exe", $"/c start \"\" \"{url}\"") { UseShellExecute = false, CreateNoWindow = true });
				return true;
			}
			catch { }

			return false;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private void CopyLink_Click(object sender, RoutedEventArgs e)
		{
			if (string.IsNullOrEmpty(_authUrl))
			{
				return;
			}

			try
			{
				System.Windows.Clipboard.SetText(_authUrl);
				StatusText.Text = "Login link copied to clipboard. Paste it into your browser to continue.";
			}
			catch (Exception ex) { StatusText.Text = $"Could not copy the link: {ex.Message}"; }
		}

		private void OnClosed(object? sender, EventArgs e)
		{
			_cts.Cancel();
		}

		private void Cancel_Click(object sender, RoutedEventArgs e)
		{
			Close();
		}
	}
}
