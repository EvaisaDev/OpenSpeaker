using System.Collections.Concurrent;
using OpenSpeaker.Speech.Audio;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Processing.Queue
{
	internal sealed class PlaybackCoordinator(IAudioPlayer sharedPlayer)
	{
		private readonly IAudioPlayer _sharedPlayer = sharedPlayer;
		private readonly ConcurrentDictionary<TtsQueueItem, IAudioPlayer> _playing = new();

		public async Task PlayAsync(TtsQueueItem item, AudioData audio, string deviceId, int volume, IAudioPlayer? overridePlayer)
		{
			IAudioPlayer player = overridePlayer ?? _sharedPlayer;
			_playing[item] = player;
			try
			{
				await player.PlayAsync(audio, deviceId, volume).ConfigureAwait(true);
			}
			finally
			{
				_ = _playing.TryRemove(item, out _);
			}
		}

		public void Stop()
		{
			_sharedPlayer.Stop();
			foreach (IAudioPlayer player in _playing.Values)
			{
				player.Stop();
			}
		}

		public void StopUser(string userId)
		{
			foreach (KeyValuePair<TtsQueueItem, IAudioPlayer> kvp in _playing)
			{
				if (kvp.Key.UserId == userId)
				{
					kvp.Value.Stop();
				}
			}
		}

		public IReadOnlyList<TtsQueueItem> GetPlayingItems()
		{
			return [.. _playing.Keys];
		}

		public bool StopId(string speechId)
		{
			foreach (KeyValuePair<TtsQueueItem, IAudioPlayer> kvp in _playing)
			{
				if (kvp.Key.SpeechId == speechId)
				{
					kvp.Value.Stop();
					return true;
				}
			}
			return false;
		}
	}
}
