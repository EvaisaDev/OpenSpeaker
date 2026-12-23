using System.IO;
using NAudio.Wave;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Speech.Audio
{
	internal sealed class NAudioPlayer : IAudioPlayer
	{
		private WaveOutEvent? _currentOutput;
		private readonly object _lock = new();

		public async Task PlayAsync(AudioData audio, string deviceId, int volume)
		{
			if (audio.IsEmpty)
			{
				return;
			}

			Stop();

			WaveOutEvent output = new();

			if (int.TryParse(deviceId, out int deviceNumber))
			{
				output.DeviceNumber = deviceNumber;
			}

			output.Volume = Math.Clamp(volume / 100f, 0f, 1f);

			lock (_lock)
			{
				_currentOutput = output;
			}

			TaskCompletionSource<bool> tcs = new();
			output.PlaybackStopped += (_, _) => tcs.TrySetResult(true);

			audio = AudioGain.Apply(audio, Math.Clamp(volume, 0, 100));
			using MemoryStream ms = new(audio.Samples);
			using RawSourceWaveStream provider = new(ms, audio.Format);
			output.Init(provider);
			output.Play();

			_ = await tcs.Task.ConfigureAwait(true);

			lock (_lock)
			{
				if (ReferenceEquals(_currentOutput, output))
				{
					_currentOutput = null;
				}
			}

			output.Dispose();
		}

		public void Stop()
		{
			lock (_lock)
			{
				_currentOutput?.Stop();
			}
		}

		public void Dispose()
		{
			Stop();
			lock (_lock)
			{
				_currentOutput?.Dispose();
				_currentOutput = null;
			}
		}
	}
}
