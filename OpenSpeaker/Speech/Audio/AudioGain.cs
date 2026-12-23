using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Speech.Audio
{
	internal static class AudioGain
	{
		public static AudioData Apply(AudioData audio, int volumePercent)
		{
			if (audio.IsEmpty || volumePercent == 100)
			{
				return audio;
			}

			if (audio.Format.BitsPerSample != 16)
			{
				return audio;
			}

			float gain = volumePercent / 100f;
			byte[] src = audio.Samples;
			byte[] dst = new byte[src.Length];
			for (int i = 0; i + 1 < src.Length; i += 2)
			{
				short sample = (short)(src[i] | (src[i + 1] << 8));
				short clamped = (short)Math.Clamp(sample * gain, short.MinValue, short.MaxValue);
				dst[i] = (byte)(clamped & 0xFF);
				dst[i + 1] = (byte)((clamped >> 8) & 0xFF);
			}
			return new AudioData { Samples = dst, Format = audio.Format };
		}
	}
}
