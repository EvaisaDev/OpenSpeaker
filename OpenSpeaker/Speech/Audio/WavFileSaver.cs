using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using NAudio.Wave;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Speech.Audio
{
	internal static class WavFileSaver
	{
		public static string Save(AudioData audio, string folder, IReadOnlyList<string> paramValues, string? aliasName, string? username)
		{
			if (audio.IsEmpty)
			{
				return string.Empty;
			}

			if (!Directory.Exists(folder))
			{
				_ = Directory.CreateDirectory(folder);
			}

			string ts = DateTime.Now.ToString("yyyyMMddTHHmmss", CultureInfo.CurrentCulture);
			string id = "_" + GenerateId();
			string paramPart = paramValues.Count > 0 ? string.Join("-", paramValues.Select(Sanitize)) + "-" : string.Empty;
			string aliasPart = string.IsNullOrEmpty(aliasName) ? string.Empty : Sanitize(aliasName) + "-";
			string userPart = string.IsNullOrEmpty(username) ? string.Empty : Sanitize(username);
			string suffix = (paramPart + aliasPart + userPart).TrimEnd('-');
			string fileName = $"{ts}{id}-{suffix}.wav";
			string path = Path.Combine(folder, fileName);

			SaveTo(audio, path);

			return path;
		}

		public static void SaveTo(AudioData audio, string path)
		{
			using MemoryStream ms = new(audio.Samples);
			using RawSourceWaveStream reader = new(ms, audio.Format);
			WaveFileWriter.CreateWaveFile(path, reader);
		}

		private static string GenerateId()
		{
			const string chars = "abcdefghijklmnopqrstuvwxyz0123456789";
			return new string([.. Enumerable.Range(0, 8).Select(_ => chars[RandomNumberGenerator.GetInt32(chars.Length)])]);
		}

		private static string Sanitize(string s)
		{
			return string.Concat(s.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
		}
	}
}
