using System.Collections.Concurrent;
using OpenSpeaker.Speech.Audio;
using OpenSpeaker.Speech.TTS;

namespace OpenSpeaker.Tests.Fakes
{
	internal sealed class PlaybackLog
	{
		private int _active;
		private int _maxActive;

		public ConcurrentQueue<int> Plays { get; } = new();
		public TimeSpan Duration { get; set; } = TimeSpan.FromMilliseconds(20);
		public int MaxConcurrent => Volatile.Read(ref _maxActive);
		public int Count => Plays.Count;

		public void Enter(int byteLength)
		{
			Plays.Enqueue(byteLength);
			int now = Interlocked.Increment(ref _active);
			int seen;
			while (now > (seen = Volatile.Read(ref _maxActive)) && Interlocked.CompareExchange(ref _maxActive, now, seen) != seen)
			{
			}
		}

		public void Exit()
		{
			_ = Interlocked.Decrement(ref _active);
		}
	}

	internal sealed class FakeAudioPlayer(PlaybackLog log) : IAudioPlayer
	{
		private readonly PlaybackLog _log = log;
		private readonly object _gate = new();
		private CancellationTokenSource? _current;

		public int StopCalls;

		public async Task PlayAsync(AudioData audio, string deviceId, int volume)
		{
			CancellationTokenSource cts = new();
			lock (_gate)
			{
				_current = cts;
			}

			_log.Enter(audio.Samples.Length);
			try
			{
				await Task.Delay(_log.Duration, cts.Token).ConfigureAwait(false);
			}
			catch (OperationCanceledException)
			{
			}
			finally
			{
				_log.Exit();
				lock (_gate)
				{
					if (ReferenceEquals(_current, cts))
					{
						_current = null;
					}
				}

				cts.Dispose();
			}
		}

		public void Stop()
		{
			_ = Interlocked.Increment(ref StopCalls);
			lock (_gate)
			{
				try
				{
					_current?.Cancel();
				}
				catch (ObjectDisposedException)
				{
				}
			}
		}

		public void Dispose()
		{
			Stop();
		}
	}
}
