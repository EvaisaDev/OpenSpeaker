using System.IO;
using NAudio.Wave;
namespace OpenSpeaker.Speech.TTS
{
	internal static class AudioDecoder
	{
		public static async Task<AudioData> DecodeAsync(byte[] bytes, string format = "mp3")
		{
			if (bytes == null || bytes.Length == 0)
			{
				return AudioData.Empty;
			}

			using MemoryStream ms = new(bytes);
			WaveStream reader = format.Equals("wav", StringComparison.OrdinalIgnoreCase)
				? new WaveFileReader(ms)
				: new Mp3FileReader(ms);
			using (reader)
			using (WaveStream pcmStream = WaveFormatConversionStream.CreatePcmStream(reader))
			using (MemoryStream pcmMs = new())
			{
				await pcmStream.CopyToAsync(pcmMs).ConfigureAwait(true);
				return new AudioData { Samples = pcmMs.ToArray(), Format = pcmStream.WaveFormat };
			}
		}
	}
}
