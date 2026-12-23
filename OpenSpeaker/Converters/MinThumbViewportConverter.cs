using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Windows.Data;
namespace OpenSpeaker.Converters
{
	[SuppressMessage("Maintainability", "CA1515", Justification = "Referenced by external theme XAML loaded at runtime.")]
	public sealed class MinThumbViewportConverter : IMultiValueConverter
	{
		public double MinThumbLength { get; set; } = 30.0;

		public object Convert(object[] values, Type targetType, object parameter, CultureInfo culture)
		{
			if (values is not [double viewportSize, double maximum, double minimum, double trackLength])
			{
				return 0.0;
			}

			double range = Math.Max(0, maximum - minimum);
			if (range == 0 || trackLength <= MinThumbLength)
			{
				return viewportSize;
			}

			double naturalThumb = trackLength * viewportSize / (range + viewportSize);
			return naturalThumb >= MinThumbLength ? viewportSize : MinThumbLength * range / (trackLength - MinThumbLength);
		}

		public object[] ConvertBack(object value, Type[] targetTypes, object parameter, CultureInfo culture)
		{
			throw new NotSupportedException();
		}
	}
}
