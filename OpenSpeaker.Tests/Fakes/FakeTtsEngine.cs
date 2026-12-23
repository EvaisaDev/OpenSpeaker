using System.Collections.Concurrent;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;

namespace OpenSpeaker.Tests.Fakes
{
	internal sealed class FakeTtsEngine : ITtsEngine
	{
		private int _active;
		private int _maxActive;

		public string EngineId => EngineIds.Sapi5;
		public bool IsConfigured => true;
		public ConcurrentQueue<string> Calls { get; } = new();
		public Func<string, Task<AudioData>>? Behavior { get; set; }
		public TimeSpan Delay { get; set; } = TimeSpan.FromMilliseconds(5);
		public int MaxConcurrent => Volatile.Read(ref _maxActive);

		public static AudioData Silence(TimeSpan length)
		{
			int bytes = (int)(44100 * 2 * length.TotalSeconds);
			if (bytes % 2 != 0)
			{
				bytes++;
			}

			return new AudioData { Samples = new byte[Math.Max(bytes, 2)] };
		}

		public async Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			Calls.Enqueue(text);
			int now = Interlocked.Increment(ref _active);
			int seen;
			while (now > (seen = Volatile.Read(ref _maxActive)) && Interlocked.CompareExchange(ref _maxActive, now, seen) != seen)
			{
			}

			try
			{
				if (Behavior != null)
				{
					return await Behavior(text).ConfigureAwait(false);
				}

				await Task.Delay(Delay).ConfigureAwait(false);
				return Silence(TimeSpan.FromMilliseconds(50));
			}
			finally
			{
				_ = Interlocked.Decrement(ref _active);
			}
		}

		public Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			IReadOnlyList<VoiceInfo> voices =
			[
				new VoiceInfo { Id = "fake-a", Name = "Fake A", EngineId = EngineId },
				new VoiceInfo { Id = "fake-b", Name = "Fake B", EngineId = EngineId },
			];
			return Task.FromResult(voices);
		}

		public void Configure(string configJson)
		{
		}

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return [];
		}

		public void Dispose()
		{
		}
	}
}
