using System.Windows;
using OpenSpeaker.Presentation.Views;

namespace OpenSpeaker.Presentation.Dialogs
{
	internal interface IDialogService
	{
		string? PickFolder(string? description = null);
		string? PickFile(string filter, string? title = null);
		void ShowInfo(string message, string title);
		void ShowWarning(string message, string title);
		void ShowError(string message, string title);
		bool Confirm(string message, string title);
		void ShowChangelog(string version, string markdown);
	}

	internal sealed class DialogService : IDialogService
	{
		public string? PickFolder(string? description = null)
		{
			using FolderBrowserDialog dialog = new();
			if (!string.IsNullOrEmpty(description))
			{
				dialog.Description = description;
			}

			return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.SelectedPath : null;
		}

		public string? PickFile(string filter, string? title = null)
		{
			using OpenFileDialog dialog = new() { Filter = filter };
			if (!string.IsNullOrEmpty(title))
			{
				dialog.Title = title;
			}

			return dialog.ShowDialog() == System.Windows.Forms.DialogResult.OK ? dialog.FileName : null;
		}

		public void ShowInfo(string message, string title)
		{
			_ = System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
		}

		public void ShowWarning(string message, string title)
		{
			_ = System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
		}

		public void ShowError(string message, string title)
		{
			_ = System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Error);
		}

		public bool Confirm(string message, string title)
		{
			return System.Windows.MessageBox.Show(message, title, System.Windows.MessageBoxButton.YesNo) == System.Windows.MessageBoxResult.Yes;
		}

		public void ShowChangelog(string version, string markdown)
		{
			Window? owner = System.Windows.Application.Current?.MainWindow;
			ChangelogWindow window = new(version, markdown);
			if (owner != null && owner.IsVisible)
			{
				window.Owner = owner;
			}

			window.Show();
		}
	}
}
