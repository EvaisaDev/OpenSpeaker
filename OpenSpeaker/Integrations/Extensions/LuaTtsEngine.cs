using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Integrations.Extensions
{
	internal sealed class LuaTtsEngine : ITtsEngine
	{
		private readonly LuaExtension _extension;

		public string EngineId { get; }
		public string DisplayName { get; }
		public IReadOnlyList<ExtAuthField> AuthFields { get; }
		public bool IsConfigured => true;

		internal LuaTtsEngine(LuaExtension extension, string engineId, string displayName, IReadOnlyList<ExtAuthField> authFields)
		{
			_extension = extension;
			EngineId = engineId;
			DisplayName = displayName;
			AuthFields = authFields;
		}

		public void Configure(string configJson)
		{
			_extension.SetAuth(EngineId, configJson);
		}

		public Task<AudioData> SynthesizeAsync(string text, string voiceId, SynthParams parameters)
		{
			return _extension.SynthesizeAsync(EngineId, text, voiceId);
		}

		public Task<IReadOnlyList<VoiceInfo>> GetVoicesAsync()
		{
			return _extension.GetVoicesAsync(EngineId);
		}

		public IReadOnlyList<EngineParameterDef> GetParameters()
		{
			return [];
		}

		public void Dispose() { }
	}
}
