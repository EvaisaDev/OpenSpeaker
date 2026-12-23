using System.IO;
using NAudio.Wave;
namespace OpenSpeaker.Speech.TTS
{
	internal sealed class AudioData
	{
		public byte[] Samples { get; init; } = [];
		public WaveFormat Format { get; init; } = new WaveFormat(44100, 16, 1);
		public TimeSpan Duration => TimeSpan.FromSeconds((double)Samples.Length / (Format.SampleRate * Format.Channels * (Format.BitsPerSample / 8)));

		public static AudioData Empty => new();
		public bool IsEmpty => Samples.Length == 0;

		public byte[] ToWavBytes()
		{
			int byteRate = Format.SampleRate * Format.Channels * (Format.BitsPerSample / 8);
			short blockAlign = (short)(Format.Channels * (Format.BitsPerSample / 8));

			using MemoryStream ms = new();
			using (BinaryWriter bw = new(ms, System.Text.Encoding.ASCII, leaveOpen: true))
			{
				bw.Write(System.Text.Encoding.ASCII.GetBytes("RIFF"));
				bw.Write(36 + Samples.Length);
				bw.Write(System.Text.Encoding.ASCII.GetBytes("WAVE"));
				bw.Write(System.Text.Encoding.ASCII.GetBytes("fmt "));
				bw.Write(16);
				bw.Write((short)1);
				bw.Write((short)Format.Channels);
				bw.Write(Format.SampleRate);
				bw.Write(byteRate);
				bw.Write(blockAlign);
				bw.Write((short)Format.BitsPerSample);
				bw.Write(System.Text.Encoding.ASCII.GetBytes("data"));
				bw.Write(Samples.Length);
				bw.Write(Samples);
			}
			return ms.ToArray();
		}

		public string ToWavBase64()
		{
			return Convert.ToBase64String(ToWavBytes());
		}
	}
}
