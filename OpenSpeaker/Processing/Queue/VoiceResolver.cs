using OpenSpeaker.Data;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Processing.Queue
{
	internal sealed record ResolvedVoice(ITtsEngine Engine, string VoiceId, SynthParams Params, string DeviceId, string AliasName, int Volume = 100, bool LowercaseText = false);

	internal sealed class VoiceResolver(TtsEngineRegistry engineRegistry, VoiceAliasRepository aliasRepo)
	{
		private readonly TtsEngineRegistry _engineRegistry = engineRegistry;
		private readonly VoiceAliasRepository _aliasRepo = aliasRepo;

		public ResolvedVoice? Resolve(TtsQueueItem item, AppSettings settings)
		{
			if (!string.IsNullOrEmpty(item.StickyVoiceEngineId))
			{
				ITtsEngine stickyEngine = _engineRegistry.GetEngine(item.StickyVoiceEngineId) ?? _engineRegistry.GetDefaultEngine();
				return new ResolvedVoice(stickyEngine, item.StickyVoiceId, SynthParams.Empty, settings.AudioOutputDeviceId, item.VoiceAliasName);
			}

			return ResolveAlias(item.VoiceAliasName, settings);
		}

		public ResolvedVoice ResolveAlias(string aliasName, AppSettings settings)
		{
			VoiceAlias? alias = _aliasRepo.GetByName(aliasName)
				?? _aliasRepo.GetByName(settings.DefaultVoiceAlias);
			if (alias == null || string.IsNullOrEmpty(alias.VoiceId))
			{
				return new ResolvedVoice(_engineRegistry.GetDefaultEngine(), string.Empty, SynthParams.Empty, settings.AudioOutputDeviceId, aliasName);
			}

			ITtsEngine engine = _engineRegistry.GetEngine(alias.EngineId) ?? _engineRegistry.GetDefaultEngine();
			string deviceId = !string.IsNullOrEmpty(alias.OutputDeviceId) ? alias.OutputDeviceId : settings.AudioOutputDeviceId;
			string resolvedName = !string.IsNullOrEmpty(alias.Name) ? alias.Name : aliasName;
			return new ResolvedVoice(engine, alias.VoiceId, SynthParams.FromJson(alias.EngineParamsJson), deviceId, resolvedName, alias.Volume, alias.LowercaseText);
		}
	}
}
