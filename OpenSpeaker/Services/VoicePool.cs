using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using OpenSpeaker.Data;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Services
{
	[SuppressMessage("Design", "CA1001", Justification = "Lives for the whole application lifetime.")]
	internal sealed class VoicePool(TtsEngineRegistry registry, DatabaseContext db, IAppLogger? logger = null)
	{
		private readonly TtsEngineRegistry _registry = registry;
		private readonly DatabaseContext _db = db;
		private readonly IAppLogger? _logger = logger;
		private List<(string EngineId, VoiceInfo Voice)>? _cache;
		private readonly SemaphoreSlim _lock = new(1, 1);

		public async Task<(string EngineId, VoiceInfo Voice)?> GetRandomAsync()
		{
			IReadOnlyList<(string EngineId, VoiceInfo Voice)> voices = await GetAllAsync().ConfigureAwait(true);
			HashSet<string> excluded = GetActiveExcludedIds();
			IReadOnlyList<(string EngineId, VoiceInfo Voice)> available = excluded.Count == 0
				? voices
				: [.. voices.Where(v => !excluded.Contains($"{v.EngineId}::{v.Voice.Id}"))];
			return available.Count == 0 ? null : available[RandomNumberGenerator.GetInt32(available.Count)];
		}

		private HashSet<string> GetActiveExcludedIds()
		{
			IgnoreProfile profile = _db.IgnoreProfiles.FindOne(p => p.IsActive);
			return profile?.ExcludedVoiceIds is { Count: > 0 } ids
				? new HashSet<string>(ids, StringComparer.OrdinalIgnoreCase)
				: [];
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task<IReadOnlyList<(string EngineId, VoiceInfo Voice)>> GetAllAsync()
		{
			await _lock.WaitAsync().ConfigureAwait(true);
			try
			{
				if (_cache != null)
				{
					return _cache;
				}

				List<(string id, ITtsEngine? engine)> allEngines = [.. _registry.GetEnabledEngineIds()
					.Select(id => (id, engine: _registry.GetEngine(id)))
					.Where(x => x.engine != null)];

				List<(string id, ITtsEngine? engine)> nativeEngines = [.. allEngines.Where(x => x.engine is not OpenSpeaker.Integrations.Extensions.LuaTtsEngine)];
				List<(string id, ITtsEngine? engine)> luaEngines = [.. allEngines.Where(x => x.engine is OpenSpeaker.Integrations.Extensions.LuaTtsEngine)];

				IEnumerable<Task<(string id, IReadOnlyList<VoiceInfo> voices)>> nativeTasks = nativeEngines.Select(async x =>
				{
					try { return (x.id, voices: await x.engine!.GetVoicesAsync().ConfigureAwait(true)); }
					catch (Exception ex) { _logger?.Warn($"VOICES :: Failed to load voices for engine {x.id}: {ex.Message}"); return (x.id, voices: (IReadOnlyList<VoiceInfo>)[]); }
				});
				(string id, IReadOnlyList<VoiceInfo> voices)[] nativeResults = await Task.WhenAll(nativeTasks).ConfigureAwait(true);

				List<(string id, IReadOnlyList<VoiceInfo> voices)> luaResults = [];
				foreach ((string? id, ITtsEngine? engine) in luaEngines)
				{
					try { luaResults.Add((id, await engine!.GetVoicesAsync().ConfigureAwait(true))); }
					catch (Exception ex) { _logger?.Warn($"VOICES :: Failed to load voices for engine {id}: {ex.Message}"); luaResults.Add((id, Array.Empty<VoiceInfo>())); }
				}

				List<(string id, VoiceInfo v)> result = [.. nativeResults.Concat(luaResults).SelectMany(r => r.voices.Select(v => (r.id, v)))];
				_cache = result;
				return result;
			}
			finally { _ = _lock.Release(); }
		}

		public void Invalidate()
		{
			_lock.Wait();
			try { _cache = null; }
			finally { _ = _lock.Release(); }
		}
	}
}
