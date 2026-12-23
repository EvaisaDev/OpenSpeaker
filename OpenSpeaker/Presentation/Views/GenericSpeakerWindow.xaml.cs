using System.Windows;
using System.Windows.Threading;
using OpenSpeaker.Presentation.ViewModels;
namespace OpenSpeaker.Presentation.Views
{
	internal sealed partial class GenericSpeakerWindow : Window
	{
		public GenericSpeakerWindow(GenericSpeakerViewModel viewModel)
		{
			InitializeComponent();
			DataContext = viewModel;
			viewModel.VoicesLoaded += (_, _) => Dispatcher.BeginInvoke(DispatcherPriority.Background, Prewarm);
		}

		private void Prewarm()
		{
			VoiceComboBox.IsDropDownOpen = true;
			_ = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => VoiceComboBox.IsDropDownOpen = false);
		}
	}
}
