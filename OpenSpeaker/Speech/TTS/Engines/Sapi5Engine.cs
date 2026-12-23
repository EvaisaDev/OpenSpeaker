using System.Speech.Synthesis;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using NAudio.Wave;
using OpenSpeaker.Models;
namespace OpenSpeaker.Speech.TTS.Engines
{
	internal sealed partial class Sapi5Engine : ITtsEngine
	{
		private static readonly IReadOnlyList<EngineParameterDef> Schema =
		[
			EngineParameterDef.Slider("rate", "Rate", -10, 10, 1, 0),
			EngineParameterDef.Slider("pitch", "Pitch", -2, 2, 1, 0)
		];

		private const int MaxPooledSynthesizers = 4;
		private readonly ConcurrentBag<SpeechSynthesizer> _pool = [];
		private int _idleCount;

		public string EngineId => EngineIds.Sapi5;
		public bool IsConfigured => true;

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return Schema;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public static string GetDefaultVoiceName()
		{
			try
			{
				using SpeechSynthesizer synth = new();
				return synth.Voice.Name;
			}
			catch { return string.Empty; }
		}

		private SpeechSynthesizer Rent()
		{
			if (_pool.TryTake(out SpeechSynthesizer? synth))
			{
				_ = Interlocked.Decrement(ref _idleCount);
				return synth;
			}
			return new SpeechSynthesizer();
		}

		private void Return(SpeechSynthesizer synth)
		{
			if (Interlocked.Increment(ref _idleCount) <= MaxPooledSynthesizers)
			{
				_pool.Add(synth);
			}
			else
			{
				_ = Interlocked.Decrement(ref _idleCount);
				synth.Dispose();
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			return await Task.Run(() =>
			{
				SpeechSynthesizer synth = Rent();
				try
				{
					if (!string.IsNullOrEmpty(voiceId))
					{
						try { synth.SelectVoice(voiceId); } catch { }
					}

					synth.Volume = 100;
					synth.Rate = Math.Clamp(parameters.Int("rate", 0), -10, 10);
					int pitch = parameters.Int("pitch", 0);
					string ssml = BuildSsml(text, pitch);
					using MemoryStream stream = new();
					synth.SetOutputToWaveStream(stream);
					synth.SpeakSsml(ssml);
					synth.SetOutputToNull();
					return new AudioData
					{
						Samples = stream.ToArray(),
						Format = new WaveFormat(22050, 16, 1)
					};
				}
				finally
				{
					Return(synth);
				}
			}).ConfigureAwait(true);
		}

		[GeneratedRegex(@"\*(\S+)")]
		private static partial Regex EmphasisPattern();

		private static string BuildInnerXml(string text)
		{
			StringBuilder sb = new();
			int lastIdx = 0;
			foreach (Match m in EmphasisPattern().Matches(text))
			{
				_ = sb.Append(System.Security.SecurityElement.Escape(text[lastIdx..m.Index]));
				_ = sb.Append(CultureInfo.CurrentCulture, $"<emphasis level=\"strong\">{System.Security.SecurityElement.Escape(m.Groups[1].Value)}</emphasis>");
				lastIdx = m.Index + m.Length;
			}
			_ = sb.Append(System.Security.SecurityElement.Escape(text[lastIdx..]));
			return sb.ToString();
		}

		private static readonly string[] PitchNames = ["x-low", "low", "medium", "high", "x-high"];

		private static string BuildSsml(string text, int pitch)
		{
			string inner = BuildInnerXml(text);
			string pitchName = PitchNames[Math.Clamp(pitch + 2, 0, 4)];
			string body = pitch != 0
				? $"<prosody pitch='{pitchName}'>{inner}</prosody>"
				: inner;
			return $"<speak version=\"1.0\" xmlns=\"http://www.w3.org/2001/10/synthesis\" xml:lang=\"en-US\">{body}</speak>";
		}

		[SuppressMessage("Globalization", "CA1304", Justification = "The culture overload hides voices in other languages.")]
		public async Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			return await Task.Run(() =>
			{
				SpeechSynthesizer synth = Rent();
				try
				{
					return synth.GetInstalledVoices()
						.Where(v => v.Enabled)
						.Select(v => new VoiceInfo
						{
							Id = v.VoiceInfo.Name,
							Name = v.VoiceInfo.Name,
							Locale = v.VoiceInfo.Culture.Name,
							Gender = v.VoiceInfo.Gender.ToString()
						})
						.ToList();
				}
				finally
				{
					Return(synth);
				}
			}).ConfigureAwait(true);
		}

		public void Configure(string configJson) { }

		public void Dispose()
		{
			while (_pool.TryTake(out SpeechSynthesizer? synth))
			{
				synth.Dispose();
			}
		}
	}
}
