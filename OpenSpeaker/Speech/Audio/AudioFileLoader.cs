using System.Diagnostics.CodeAnalysis;
using System.IO;
using NAudio.Wave;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Speech.Audio
{
	internal static class AudioFileLoader
	{
		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public static async Task<AudioData> LoadAsync(string path)
		{
			if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
			{
				return AudioData.Empty;
			}

			try
			{
				using FileStream fs = File.OpenRead(path);
				using MemoryStream ms = new();
				await fs.CopyToAsync(ms).ConfigureAwait(true);
				ms.Position = 0;
				using WaveStream reader = path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)
					? new WaveFileReader(ms)
					: new Mp3FileReader(ms);
				using WaveStream pcm = WaveFormatConversionStream.CreatePcmStream(reader);
				using MemoryStream outMs = new();
				await pcm.CopyToAsync(outMs).ConfigureAwait(true);
				return new AudioData { Samples = outMs.ToArray(), Format = pcm.WaveFormat };
			}
			catch { return AudioData.Empty; }
		}
	}
}
