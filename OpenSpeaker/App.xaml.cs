using System.Diagnostics.CodeAnalysis;
using System.Windows;
using System.Windows.Controls;
using OpenSpeaker.Core;
using OpenSpeaker.Localization;
using OpenSpeaker.Models;
using OpenSpeaker.Services;
using OpenSpeaker.Integrations.Sync;
using OpenSpeaker.Themes;
using OpenSpeaker.Presentation.ViewModels;
namespace OpenSpeaker
{
	[SuppressMessage("Design", "CA1001", Justification = "Disposed in shutdown and profile switch paths.")]
	internal sealed partial class App : Application
	{
		private AppBootstrapper? _boot;
		private MainWindow? _window;
		private ProfileService? _profileService;
		private ProfileViewModel? _profileVm;

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		protected override async void OnStartup(StartupEventArgs e)
		{
			base.OnStartup(e);

			DispatcherUnhandledException += (_, ex) =>
			{
				string msg = $"Unhandled exception:\n\n{ex.Exception.GetType().Name}: {ex.Exception.Message}\n\n{ex.Exception.StackTrace}";
				_boot?.Logger?.Error("UNHANDLED", ex.Exception);
				System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log"), $"[{DateTime.Now:O}] {msg}\n\n");
				_ = MessageBox.Show(msg, "Error", MessageBoxButton.OK, MessageBoxImage.Error);
				ex.Handled = true;
			};

			AppDomain.CurrentDomain.UnhandledException += (_, ex) =>
			{
				Exception? e2 = ex.ExceptionObject as Exception;
				string msg = $"Fatal exception:\n\n{e2?.GetType().Name}: {e2?.Message}\n\n{e2?.StackTrace}";
				_boot?.Logger?.Error("FATAL", e2);
				System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log"), $"[{DateTime.Now:O}] {msg}\n\n");
				_ = MessageBox.Show(msg, "Fatal Error", MessageBoxButton.OK, MessageBoxImage.Error);
			};

			EventManager.RegisterClassHandler(
				typeof(FrameworkElement),
				ToolTipService.ToolTipOpeningEvent,
				new ToolTipEventHandler(OnGlobalToolTipOpening));

			try
			{
				string appDir = AppDomain.CurrentDomain.BaseDirectory;
				_profileService = new ProfileService(appDir);
				ProfileManifest manifest = _profileService.Load();

				_profileVm = new ProfileViewModel(_profileService)
				{
					OnSwitch = name => _ = SwitchProfileAsync(name)
				};

				_boot = new AppBootstrapper(_profileService.GetDbPath(manifest.ActiveProfile));

				AppSettings settings = _boot.SettingsRepo.GetSettings();
				ThemeService.Apply(settings.Theme);
				LocalizationService.Load(settings.Language);
				UiController.Instance.ShowTooltips = settings.ShowTooltips;

				await _boot.StartAsync().ConfigureAwait(true);

				_window = new MainWindow(_boot, CreateMainViewModel(_boot));
				_window.Show();
				_ = _window.Activate();
			}
			catch (Exception ex)
			{
				System.IO.File.AppendAllText(System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "crash.log"), $"[{DateTime.Now:O}] Startup failed: {ex}\n\n");
				_ = MessageBox.Show($"OpenSpeaker failed to start:\n\n{ex.Message}", "Startup Error", MessageBoxButton.OK, MessageBoxImage.Error);
				Shutdown(1);
			}
		}

		private MainWindowViewModel CreateMainViewModel(AppBootstrapper boot)
		{
			return new MainWindowViewModel(boot, _profileVm!)
			{
				OnSyncApply = (json, source, filter) => ApplySyncAsync(json, source, filter)
			};
		}

		private async Task SwitchProfileAsync(string name)
		{
			if (_profileService == null)
			{
				return;
			}

			_profileService.SetActive(name);
			await ReloadAsync(_profileService.GetDbPath(name), null).ConfigureAwait(true);
		}

		private async Task ApplySyncAsync(string json, SyncInstanceInfo source, Func<string, bool> includeCollection)
		{
			if (_profileService == null)
			{
				return;
			}

			string dbPath = _profileService.GetDbPath(_profileService.Load().ActiveProfile);
			await ReloadAsync(dbPath, () => Task.Run(() => DatabaseSnapshot.Apply(dbPath, json, includeCollection))).ConfigureAwait(true);
			_boot?.Logger.Info($"SYNC :: Replaced local data with snapshot from {source.InstanceName} ({source.Endpoint})");
		}

		private async Task ReloadAsync(string dbPath, Func<Task>? whileClosed)
		{
			if (_boot == null || _window == null || _profileVm == null)
			{
				return;
			}

			await _boot.StopAsync().ConfigureAwait(true);
			_boot.Dispose();

			try
			{
				if (whileClosed != null)
				{
					await whileClosed().ConfigureAwait(true);
				}
			}
			finally
			{
				_boot = new AppBootstrapper(dbPath);
			}

			AppSettings settings = _boot.SettingsRepo.GetSettings();
			ThemeService.Apply(settings.Theme);
			LocalizationService.Load(settings.Language);
			UiController.Instance.ShowTooltips = settings.ShowTooltips;

			await _boot.StartAsync().ConfigureAwait(true);

			(_window.DataContext as IDisposable)?.Dispose();

			_window.SetBootstrapper(_boot);
			_window.DataContext = CreateMainViewModel(_boot);
		}

		private static void OnGlobalToolTipOpening(object sender, ToolTipEventArgs e)
		{
			if (!UiController.Instance.ShowTooltips)
			{
				e.Handled = true;
			}
		}

		protected override async void OnExit(ExitEventArgs e)
		{
			if (_boot != null)
			{
				await _boot.StopAsync().ConfigureAwait(true);
			}

			base.OnExit(e);
		}
	}
}
