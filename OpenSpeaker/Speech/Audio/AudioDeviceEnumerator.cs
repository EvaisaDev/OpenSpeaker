using System.Globalization;
using NAudio.Wave;
using OpenSpeaker.Infrastructure.Logging;
namespace OpenSpeaker.Speech.Audio
{
	internal sealed class AudioDeviceEnumerator(IAppLogger? logger = null)
	{
		private readonly IAppLogger? _logger = logger;

		public IReadOnlyList<AudioDeviceInfo> GetOutputDevices()
		{
			List<AudioDeviceInfo> devices = [new AudioDeviceInfo { Id = string.Empty, Name = "System Default", IsDefault = true }];

			_logger?.Info($"AUDIO :: WaveOut.DeviceCount = {WaveOut.DeviceCount}");
			for (int i = 0; i < WaveOut.DeviceCount; i++)
			{
				WaveOutCapabilities caps = WaveOut.GetCapabilities(i);
				_logger?.Info($"AUDIO :: Output device {i}: {caps.ProductName}");
				devices.Add(new AudioDeviceInfo { Id = i.ToString(CultureInfo.CurrentCulture), Name = caps.ProductName, IsDefault = false });
			}

			_logger?.Info($"AUDIO :: Total output devices loaded: {devices.Count}");
			return devices;
		}

		public static IReadOnlyList<AudioDeviceInfo> GetInputDevices()
		{
			List<AudioDeviceInfo> devices = [];

			for (int i = 0; i < WaveIn.DeviceCount; i++)
			{
				WaveInCapabilities caps = WaveIn.GetCapabilities(i);
				devices.Add(new AudioDeviceInfo { Id = i.ToString(CultureInfo.CurrentCulture), Name = caps.ProductName, IsDefault = i == 0 });
			}

			return devices;
		}
	}
}
