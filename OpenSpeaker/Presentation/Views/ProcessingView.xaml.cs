using System.Diagnostics.CodeAnalysis;
namespace OpenSpeaker.Presentation.Views
{
	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by XAML.")]
	internal sealed partial class ProcessingView : System.Windows.Controls.UserControl
	{
		public ProcessingView()
		{
			InitializeComponent();
		}
	}
}
