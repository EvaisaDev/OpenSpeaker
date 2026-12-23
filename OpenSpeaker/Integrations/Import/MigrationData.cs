namespace OpenSpeaker.Integrations.Import
{
	internal sealed record MigrationEngineConfig(
		string TargetEngineId,
		IReadOnlyDictionary<string, string> FieldMap
	);

	internal sealed record MigrationData(
		IReadOnlyDictionary<string, string> VoiceEngineRemap,
		IReadOnlyDictionary<string, MigrationEngineConfig> EngineConfigs
	)
	{
		public static readonly MigrationData Empty = new(
			new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
			new Dictionary<string, MigrationEngineConfig>(StringComparer.OrdinalIgnoreCase)
		);
	}
}
