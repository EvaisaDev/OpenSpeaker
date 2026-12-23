using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Speech.Audio
{
	internal interface IAudioPlayer : IDisposable
	{
		Task PlayAsync(AudioData audio, string deviceId, int volume);
		void Stop();
	}
}
