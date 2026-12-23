using System.Windows;
using OpenSpeaker.Presentation.ViewModels;
namespace OpenSpeaker.Presentation.Views
{
	internal sealed partial class EngineConfigWindow : Window
	{
		public EngineConfigWindow(EngineConfigViewModel vm)
		{
			InitializeComponent();
			DataContext = vm;
		}
	}
}
