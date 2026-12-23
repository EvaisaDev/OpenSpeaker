using System.Windows;
using OpenSpeaker.Presentation.ViewModels;
namespace OpenSpeaker.Presentation.Views
{
	internal sealed partial class SyncWindow : Window
	{
		public SyncWindow(SyncViewModel viewModel)
		{
			InitializeComponent();
			DataContext = viewModel;
			viewModel.RequestClose = () => Dispatcher.Invoke(Close);
			Loaded += async (_, _) => await viewModel.RefreshAsync().ConfigureAwait(true);
			Closing += (_, e) => { if (viewModel.IsBusy) { e.Cancel = true; } };
		}
	}
}
