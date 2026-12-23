using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS.Engines;
namespace OpenSpeaker.Speech.TTS
{
	internal sealed class TtsEngineRegistry : IDisposable
	{
		private readonly Dictionary<string, ITtsEngine> _engines = [];
		private readonly Dictionary<string, string> _displayNames = [];
		private readonly DatabaseContext _db;
		private readonly ExtensionManager? _extensions;
		private readonly IAppLogger? _logger;


		public TtsEngineRegistry(DatabaseContext db, ExtensionManager? extensions = null, IAppLogger? logger = null)
		{
			_db = db;
			_extensions = extensions;
			_logger = logger;
			LoadEngines();
		}

		private void LoadEngines()
		{
			_logger?.Info("[TtsEngineRegistry] LoadEngines called");

			EngineConfig sapi5Config = _db.EngineConfigs.FindOne(c => c.EngineId == EngineIds.Sapi5)
				?? new EngineConfig { EngineId = EngineIds.Sapi5, Enabled = true };

			if (!_engines.ContainsKey(EngineIds.Sapi5))
			{
				_engines[EngineIds.Sapi5] = TtsEngineFactory.Create(sapi5Config, _logger);
				_displayNames[EngineIds.Sapi5] = TtsEngineFactory.GetDisplayName(EngineIds.Sapi5);
			}

			List<string> allExtEngines = _extensions?.SpeechEngines.Select(e => e.EngineId).ToList() ?? [];
			_logger?.Info($"[TtsEngineRegistry] Available extension speech engines: [{string.Join(", ", allExtEngines)}]");

			List<EngineConfig> enabledConfigs = [.. _db.EngineConfigs.FindAll().Where(c => c.Enabled && c.EngineId != EngineIds.Sapi5)];
			_logger?.Info($"[TtsEngineRegistry] Enabled engine configs in DB: [{string.Join(", ", enabledConfigs.Select(c => c.EngineId))}]");

			foreach (EngineConfig config in enabledConfigs)
			{
				if (config.EngineId.StartsWith("ext:", StringComparison.Ordinal) && _extensions != null)
				{
					_logger?.Info($"[TtsEngineRegistry] Processing ext engine: engineId={config.EngineId} config={LuaExtension.MaskConfig(config.ConfigJson)}");
					LuaTtsEngine? luaEngine = _extensions.SpeechEngines.FirstOrDefault(e => e.EngineId == config.EngineId);
					if (luaEngine == null)
					{
						_logger?.Warn($"[TtsEngineRegistry] No LuaTtsEngine found for {config.EngineId} - extension may not be loaded");
						continue;
					}
					_logger?.Info($"[TtsEngineRegistry] Found LuaTtsEngine for {config.EngineId}, calling Configure with config={LuaExtension.MaskConfig(config.ConfigJson)}");
					luaEngine.Configure(config.ConfigJson ?? "{}");
					_engines[luaEngine.EngineId] = luaEngine;
					_displayNames[luaEngine.EngineId] = luaEngine.DisplayName;
					_logger?.Info($"[TtsEngineRegistry] Registered ext engine {luaEngine.EngineId} ({luaEngine.DisplayName})");
				}
				else
				{
					_engines[config.EngineId] = TtsEngineFactory.Create(config, _logger);
					_displayNames[config.EngineId] = TtsEngineFactory.GetDisplayName(config.EngineId);
				}
			}

			foreach (CustomApiDefinition? def in _db.CustomApis.FindAll().Where(d => d.Enabled))
			{
				CustomApiEngine engine = new(def);
				_engines[engine.EngineId] = engine;
				_displayNames[engine.EngineId] = def.Name;
			}
		}

		public ITtsEngine? GetEngine(string engineId)
		{
			return _engines.TryGetValue(engineId, out ITtsEngine? engine) ? engine : null;
		}

		public ITtsEngine GetDefaultEngine()
		{
			return _engines.TryGetValue(EngineIds.Sapi5, out ITtsEngine? engine) ? engine : _engines.Values.FirstOrDefault() ?? throw new InvalidOperationException("No TTS engine available.");
		}

		public IReadOnlyList<string> GetEnabledEngineIds()
		{
			return [.. _engines.Keys];
		}

		public string GetDisplayName(string engineId)
		{
			return _displayNames.TryGetValue(engineId, out string? name) ? name : engineId;
		}

		private void DisposeOwnedEngines()
		{
			foreach (KeyValuePair<string, ITtsEngine> kv in _engines)
			{
				if (!kv.Key.StartsWith("ext:", StringComparison.Ordinal))
				{
					kv.Value.Dispose();
				}
			}
		}

		public void Reload()
		{
			DisposeOwnedEngines();
			_engines.Clear();
			_displayNames.Clear();
			LoadEngines();
		}

		public void Dispose()
		{
			DisposeOwnedEngines();
			_engines.Clear();
		}
	}
}
