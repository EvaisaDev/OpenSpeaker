using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.IO;
using System.Text.Json;
using LiteDB;
using STJ = System.Text.Json;
using OpenSpeaker.Data;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;
using System.Text.Json.Nodes;
namespace OpenSpeaker.Integrations.Import
{
	internal sealed record ImportResult(
		int UsersImported,
		int AliasesImported,
		int EventsImported,
		int RewardsImported,
		int EnginesImported,
		bool AuthImported,
		List<string> Warnings);

	internal sealed class SpeakerBotImporter(
		SettingsRepository settingsRepo,
		VoiceAliasRepository aliasRepo,
		EventConfigRepository eventRepo,
		ChannelRewardRepository rewardRepo,
		DatabaseContext db,
		TtsEngineRegistry? engineRegistry = null,
		IAppLogger? logger = null)
	{
		private readonly SettingsRepository _settingsRepo = settingsRepo;
		private readonly VoiceAliasRepository _aliasRepo = aliasRepo;
		private readonly EventConfigRepository _eventRepo = eventRepo;
		private readonly ChannelRewardRepository _rewardRepo = rewardRepo;
		private readonly DatabaseContext _db = db;
		private readonly TtsEngineRegistry? _engineRegistry = engineRegistry;
		private readonly IAppLogger? _logger = logger;

		private static readonly STJ.JsonSerializerOptions JsonOpts = new() { PropertyNameCaseInsensitive = true };

		private static readonly Dictionary<int, string> EventTypeMap = new()
		{
			[0] = EventTypes.Follow,
			[1] = EventTypes.Sub,
			[2] = EventTypes.Resub,
			[3] = EventTypes.Resub,
			[4] = EventTypes.Resub,
			[5] = EventTypes.GiftSub,
			[6] = EventTypes.GiftSub,
			[8] = EventTypes.Raid,
			[9] = EventTypes.Cheer,
			[10] = EventTypes.Cheer,
			[12] = EventTypes.ChannelPoint,
			[13] = EventTypes.GiftBomb,
			[14] = EventTypes.GiftBomb,
			[15] = EventTypes.HypeTrain,
			[16] = EventTypes.HypeTrain,
			[17] = EventTypes.HypeTrain,
			[18] = EventTypes.Goal,
			[19] = EventTypes.Goal,
		};

		public ImportResult Import(string folder, IProgress<string>? stageProgress = null, IProgress<string>? detailProgress = null, MigrationData? migration = null)
		{
			List<string> warnings = [];

			string dataDir = Path.Combine(folder, "data");
			if (!Directory.Exists(dataDir) || !File.Exists(Path.Combine(dataDir, "settings.json")))
			{
				dataDir = folder;
			}

			string settingsPath = Path.Combine(dataDir, "settings.json");
			string usersPath = Path.Combine(dataDir, "users.dat");
			string aliasesPath = Path.Combine(dataDir, "voicealiases.dat");
			string pastVoicesPath = Path.Combine(dataDir, "past_voices.db");

			if (!File.Exists(settingsPath))
			{
				throw new FileNotFoundException("settings.json not found. Select the Speaker.bot install folder or its data subfolder.");
			}

			stageProgress?.Report("Reading data files...");
			SbSettings settings = STJ.JsonSerializer.Deserialize<SbSettings>(File.ReadAllText(settingsPath), JsonOpts)!;
			SbAliasesFile aliases = File.Exists(aliasesPath)
				? STJ.JsonSerializer.Deserialize<SbAliasesFile>(File.ReadAllText(aliasesPath), JsonOpts)!
				: new SbAliasesFile();
			SbUsersFile usersFile = File.Exists(usersPath)
				? STJ.JsonSerializer.Deserialize<SbUsersFile>(File.ReadAllText(usersPath), JsonOpts)!
				: new SbUsersFile();
			detailProgress?.Report($"settings.json, voicealiases.dat, users.dat");

			Dictionary<string, string> aliasGuidToName = aliases.Aliases.ToDictionary(a => a.Id, a => a.Name, StringComparer.OrdinalIgnoreCase);

			stageProgress?.Report("Importing engine configs...");
			int importedEngines = ImportEngineConfigs(settings.TextToSpeech, migration, detailProgress);

			stageProgress?.Report($"Importing {aliases.Aliases.Count} voice aliases...");
			if (migration != null && migration.VoiceEngineRemap.Count > 0)
			{
				string remapStr = string.Join(", ", migration.VoiceEngineRemap.Select(k => $"{k.Key}→{k.Value}"));
				_logger?.Info($"[Import] Voice engine remaps active: {remapStr}");
				detailProgress?.Report($"Voice remaps: {remapStr}");
			}
			else
			{
				_logger?.Info("[Import] No voice engine remaps (no migration hooks registered)");
			}

			Dictionary<string, Dictionary<string, string>> voiceNameToId = BuildVoiceNameToIdCache(migration);
			int importedAliases = ImportAliases(aliases, migration, voiceNameToId, detailProgress);

			stageProgress?.Report("Reading voice history...");
			Dictionary<string, List<PastVoiceEntry>> pastVoices = ReadPastVoices(pastVoicesPath, warnings);
			detailProgress?.Report(pastVoices.Count > 0 ? $"Found history for {pastVoices.Count} users" : "No voice history found");

			stageProgress?.Report($"Importing {usersFile.Users.Count} users...");
			int importedUsers = ImportUsers(usersFile, aliasGuidToName, pastVoices, migration, detailProgress);

			stageProgress?.Report("Importing events...");
			int importedEvents = ImportEvents(settings, aliasGuidToName, detailProgress);

			stageProgress?.Report($"Importing {settings.ChannelPoints.Rewards.Count} channel rewards...");
			int importedRewards = ImportRewards(settings, aliasGuidToName, detailProgress);

			stageProgress?.Report("Importing Twitch account...");
			bool authImported = ImportTwitchAuth(Path.Combine(dataDir, "auth.db"), warnings, detailProgress);

			stageProgress?.Report($"Importing {settings.CustomCommands.Commands.Count} custom commands...");
			ImportCustomCommands(settings, aliasGuidToName, detailProgress);

			stageProgress?.Report($"Importing {settings.Replacements.Count} replacements...");
			ImportReplacements(settings, detailProgress);

			stageProgress?.Report($"Importing {settings.BadWords.Count} bad words...");
			ImportBadWords(settings, detailProgress);

			stageProgress?.Report($"Importing {settings.IgnoredVoicesProfiles.Count} ignored voice profiles...");
			ImportIgnoredVoicesProfiles(settings, detailProgress);

			stageProgress?.Report("Applying general settings...");
			ImportSettings(settings, aliasGuidToName);
			detailProgress?.Report("Done");

			return new ImportResult(importedUsers, importedAliases, importedEvents, importedRewards, importedEngines, authImported, warnings);
		}

		private static readonly string[] BuiltInEnginesNeedingNameResolution = [EngineIds.ElevenLabs];

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private Dictionary<string, Dictionary<string, string>> BuildVoiceNameToIdCache(MigrationData? migration)
		{
			Dictionary<string, Dictionary<string, string>> cache = new(StringComparer.OrdinalIgnoreCase);
			if (_engineRegistry == null)
			{
				_logger?.Warn($"[Import] BuildVoiceNameToIdCache: skipped (no engineRegistry)");
				return cache;
			}

			List<string> targetEngineIds = [.. (migration?.VoiceEngineRemap.Values
				.Where(v => v.StartsWith("ext:", StringComparison.OrdinalIgnoreCase))
				.Distinct(StringComparer.OrdinalIgnoreCase) ?? [])
				.Concat(BuiltInEnginesNeedingNameResolution)
				.Distinct(StringComparer.OrdinalIgnoreCase)];

			_logger?.Info($"[Import] BuildVoiceNameToIdCache: fetching voices for: [{string.Join(", ", targetEngineIds)}]");

			foreach (string engineId in targetEngineIds)
			{
				ITtsEngine? engine = _engineRegistry.GetEngine(engineId);
				if (engine == null)
				{
					_logger?.Warn($"[Import] BuildVoiceNameToIdCache: engine \"{engineId}\" not found in registry");
					continue;
				}
				try
				{
					IReadOnlyList<VoiceInfo> voices = engine.GetVoicesAsync().GetAwaiter().GetResult();
					_logger?.Info($"[Import] BuildVoiceNameToIdCache: got {voices.Count} voices from {engineId}");
					Dictionary<string, string> nameToId = new(StringComparer.OrdinalIgnoreCase);
					foreach (VoiceInfo v in voices)
					{
						_logger?.Info($"[Import]   voice id=\"{v.Id}\" name=\"{v.Name}\"");
						if (!string.IsNullOrEmpty(v.Name) && !string.IsNullOrEmpty(v.Id))
						{
							nameToId[v.Name] = v.Id;
						}
					}
					cache[engineId] = nameToId;
					_logger?.Info($"[Import] Built voice cache for {engineId}: {nameToId.Count} entries");
				}
				catch (Exception ex)
				{
					_logger?.Warn($"[Import] Could not fetch voices for {engineId}: {ex.Message}");
				}
			}

			return cache;
		}

		private int ImportAliases(SbAliasesFile aliasesFile, MigrationData? migration, Dictionary<string, Dictionary<string, string>> voiceNameToId, IProgress<string>? detail)
		{
			int count = 0;
			foreach (SbAlias sbAlias in aliasesFile.Aliases)
			{
				VoiceAlias alias = _aliasRepo.GetByName(sbAlias.Name) ?? new VoiceAlias();
				alias.Name = sbAlias.Name;
				if (!string.IsNullOrEmpty(sbAlias.AudioDevice))
				{
					alias.OutputDeviceId = sbAlias.AudioDevice;
				}

				_logger?.Info($"[Import] Alias \"{sbAlias.Name}\": {sbAlias.Voices.Count} voice(s) in SpeakerBot data");
				if (sbAlias.Voices.Count > 0)
				{
					string rawVoiceName = sbAlias.Voices[0].Name;
					_logger?.Info($"[Import] Alias \"{sbAlias.Name}\": raw voice name = \"{rawVoiceName}\"");
					(string? engineId, string? voiceId) = ParseVoiceName(rawVoiceName);
					_logger?.Info($"[Import] Alias \"{sbAlias.Name}\": parsed engineId=\"{engineId}\" voiceId=\"{voiceId}\"");

					string? remappedEngineId = null;
					if (migration?.VoiceEngineRemap.TryGetValue(engineId, out remappedEngineId) == true)
					{
						_logger?.Info($"[Import] Alias \"{sbAlias.Name}\": remapping engine {engineId} → {remappedEngineId}");
						engineId = remappedEngineId;
					}
					else
					{
						_logger?.Info($"[Import] Alias \"{sbAlias.Name}\": no engine remap for \"{engineId}\" (remap count={migration?.VoiceEngineRemap.Count ?? 0})");
					}

					string resolveEngineId = remappedEngineId ?? engineId;
					if (voiceNameToId.TryGetValue(resolveEngineId, out Dictionary<string, string>? nameMap))
					{
						_logger?.Info($"[Import] Alias \"{sbAlias.Name}\": resolving voice \"{voiceId}\" via {resolveEngineId} cache ({nameMap.Count} entries)");
						if (nameMap.TryGetValue(voiceId, out string? resolvedId))
						{
							_logger?.Info($"[Import] Alias \"{sbAlias.Name}\": resolved voice \"{voiceId}\" → \"{resolvedId}\"");
							voiceId = resolvedId;
						}
						else
						{
							_logger?.Warn($"[Import] Alias \"{sbAlias.Name}\": no match for \"{voiceId}\" in {resolveEngineId} cache");
						}
					}

					alias.EngineId = engineId;
					alias.VoiceId = voiceId;
					alias.Volume = (int)Math.Round(sbAlias.Voices[0].Volume * 100);
					alias.VoiceIds = [.. sbAlias.Voices
						.Select(v =>
						{
							(string _, string? vid) = ParseVoiceName(v.Name);
							return voiceNameToId.TryGetValue(resolveEngineId, out Dictionary<string, string>? nm) && nm.TryGetValue(vid, out string? rid)
								? rid
								: vid; })
						.Where(id => !string.IsNullOrEmpty(id))
						.Distinct()];

					SbVoice sbVoice = sbAlias.Voices[0];
					double pitch = sbVoice.Pitch;
					double rate = sbVoice.Rate;

					Dictionary<string, string> engineParams = [];

					if (engineId == EngineIds.ElevenLabs)
					{
						string? model = ParseElevenLabsModel(sbAlias.Voices[0].Name);
						if (model != null)
						{
							engineParams["model"] = model;
						}

						if (pitch != 0)
						{
							engineParams["similarity_boost"] = (pitch / 100.0).ToString("G", CultureInfo.CurrentCulture);
						}

						if (rate != 0)
						{
							engineParams["stability"] = (rate / 100.0).ToString("G", CultureInfo.CurrentCulture);
						}
					}
					else if (engineId is EngineIds.Sapi5 or EngineIds.Azure)
					{
						if (pitch != 0)
						{
							engineParams["pitch"] = pitch.ToString("G", CultureInfo.CurrentCulture);
						}

						if (rate != 0)
						{
							engineParams["rate"] = rate.ToString("G", CultureInfo.CurrentCulture);
						}
					}
					else if (engineId == EngineIds.CereProc)
					{
						engineParams["pitch"] = pitch.ToString("G", CultureInfo.CurrentCulture);
						engineParams["speed"] = rate.ToString("G", CultureInfo.CurrentCulture);
					}
					else if (engineId == EngineIds.GoogleCloud)
					{
						if (pitch != 0)
						{
							engineParams["pitch"] = pitch.ToString("G", CultureInfo.CurrentCulture);
						}

						if (rate != 0)
						{
							engineParams["speaking_rate"] = rate.ToString("G", CultureInfo.CurrentCulture);
						}
					}
					else if (engineId == EngineIds.Acapela)
					{
						if (pitch != 0)
						{
							engineParams["pitch"] = pitch.ToString("G", CultureInfo.CurrentCulture);
						}

						if (rate != 0)
						{
							engineParams["rate"] = rate.ToString("G", CultureInfo.CurrentCulture);
						}
					}

					if (engineParams.Count > 0)
					{
						alias.EngineParamsJson = STJ.JsonSerializer.Serialize(engineParams);
					}
				}

				_aliasRepo.Upsert(alias);
				detail?.Report(sbAlias.Name);
				count++;
			}
			return count;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static Dictionary<string, List<PastVoiceEntry>> ReadPastVoices(string path, List<string> warnings)
		{
			Dictionary<string, List<PastVoiceEntry>> result = new(StringComparer.OrdinalIgnoreCase);
			if (!File.Exists(path))
			{
				return result;
			}

			try
			{
				using LiteDatabase db = new($"Filename={path};ReadOnly=true");
				foreach (string? colName in db.GetCollectionNames())
				{
					foreach (BsonDocument? doc in db.GetCollection(colName).FindAll())
					{
						string? userId = GetStr(doc, "UserId") ?? GetStr(doc, "userId");
						string? voiceId = GetStr(doc, "VoiceId") ?? GetStr(doc, "voiceId");
						if (string.IsNullOrEmpty(userId) || string.IsNullOrEmpty(voiceId))
						{
							continue;
						}

						string engineId = GetStr(doc, "EngineId") ?? GetStr(doc, "engineId") ?? EngineIds.Sapi5;
						DateTime lastUsed = doc.ContainsKey("LastUsed") ? doc["LastUsed"].AsDateTime
									 : doc.ContainsKey("lastUsed") ? doc["lastUsed"].AsDateTime
									 : DateTime.UtcNow;

						if (!result.TryGetValue(userId, out List<PastVoiceEntry>? value))
						{
							value = [];
							result[userId] = value;
						}

						value.Add(new PastVoiceEntry { VoiceId = voiceId, EngineId = engineId, LastUsed = lastUsed });
					}
				}
			}
			catch
			{
				warnings.Add("Could not read past voice history.");
			}

			return result;
		}

		private int ImportUsers(SbUsersFile usersFile, Dictionary<string, string> aliasGuidToName, Dictionary<string, List<PastVoiceEntry>> pastVoices, MigrationData? migration, IProgress<string>? detail)
		{
			int total = usersFile.Users.Count;
			int batchSize = total > 500 ? 50 : total > 100 ? 25 : 1;

			Dictionary<string, UserRecord> existing = _db.Users
				.FindAll()
				.Where(u => !string.IsNullOrEmpty(u.TwitchId))
				.ToDictionary(u => u.TwitchId, StringComparer.OrdinalIgnoreCase);

			int count = 0;
			List<UserRecord> records = new(total);

			foreach ((string _, SbUser? sbUser) in usersFile.Users)
			{
				_ = existing.TryGetValue(sbUser.Id, out UserRecord? user);
				user ??= new UserRecord();

				user.TwitchId = sbUser.Id;
				user.Username = sbUser.Name;
				user.Nickname = sbUser.Nickname ?? string.Empty;
				user.IsIgnored = sbUser.Ignored;
				user.IsForced = sbUser.Forced;
				user.IsRegular = sbUser.Regular;
				user.IsSubscribed = sbUser.Subscribed;
				user.LastActive = sbUser.LastActive;
				user.Role = MapRole(sbUser.Role);

				if (!string.IsNullOrEmpty(sbUser.Voice) && aliasGuidToName.TryGetValue(sbUser.Voice, out string? aliasName))
				{
					user.AliasName = aliasName;
				}

				if (pastVoices.TryGetValue(sbUser.Id, out List<PastVoiceEntry>? pv))
				{
					user.PastVoices = migration?.VoiceEngineRemap.Count > 0
						? [.. pv.Select(e => migration.VoiceEngineRemap.TryGetValue(e.EngineId, out string? r)
							? new PastVoiceEntry { VoiceId = e.VoiceId, EngineId = r, LastUsed = e.LastUsed }
							: e)]
						: pv;
				}

				records.Add(user);
				count++;

				if (detail != null && count % batchSize == 0)
				{
					detail.Report($"[{count} / {total}] {sbUser.Name}");
				}
			}

			if (detail != null && count % batchSize != 0)
			{
				detail.Report($"[{count} / {total}] preparing bulk write...");
			}

			_ = _db.Users.Upsert(records);
			detail?.Report($"Wrote {count} users to database");

			return count;
		}

		private int ImportEvents(SbSettings settings, Dictionary<string, string> aliasGuidToName, IProgress<string>? detail)
		{
			IEnumerable<IGrouping<string, SbEventString>> grouped = settings.Events.EventStrings
				.Where(e => EventTypeMap.ContainsKey(e.Type))
				.GroupBy(e => EventTypeMap[e.Type]);

			int count = 0;
			foreach (IGrouping<string, SbEventString> group in grouped)
			{
				string eventType = group.Key;
				EventConfig config = _eventRepo.GetByEventType(eventType) ?? new EventConfig { EventType = eventType };

				config.Enabled = GetEventEnabled(settings.Events, eventType);
				config.State = new EventState
				{
					Enabled = config.Enabled,
					MinRaidViewers = settings.Events.RaidMinRaiders,
					MinBits = settings.Events.CheerMinAmount,
				};

				config.Messages = [.. group.Select(e => new EventMessage
				{
					Template = ConvertTemplate(e.Template),
					Weight = Math.Max(1, (int)Math.Round(e.Weight == 0 ? 1 : e.Weight)),
					Enabled = e.Enabled,
				})];

				if (!string.IsNullOrEmpty(settings.Events.Voice) &&
					aliasGuidToName.TryGetValue(settings.Events.Voice, out string? voiceAlias))
				{
					config.VoiceAliasOverride = voiceAlias;
				}

				_eventRepo.Upsert(config);
				detail?.Report($"{eventType} ({config.Messages.Count} messages, {(config.Enabled ? "enabled" : "disabled")})");
				count++;
			}
			return count;
		}

		private int ImportRewards(SbSettings settings, Dictionary<string, string> aliasGuidToName, IProgress<string>? detail)
		{
			const string nullGuid = "00000000-0000-0000-0000-000000000000";
			int count = 0;

			foreach (SbReward sbReward in settings.ChannelPoints.Rewards)
			{
				ChannelReward reward = _rewardRepo.GetByTwitchId(sbReward.Id) ?? new ChannelReward();
				reward.TwitchRewardId = sbReward.Id;
				reward.Title = sbReward.Name;
				reward.Cost = sbReward.Cost;
				reward.IsIgnored = sbReward.Ignored;
				reward.SayInput = sbReward.SayInput;
				reward.Messages = [.. sbReward.Messages.Select(m => new EventMessage
				{
					Template = m.Template,
					Weight = Math.Max(1, (int)Math.Round(m.Weight == 0 ? 1 : m.Weight)),
					Enabled = m.Enabled,
				})];

				if (!string.IsNullOrEmpty(sbReward.Voice) && sbReward.Voice != nullGuid &&
					aliasGuidToName.TryGetValue(sbReward.Voice, out string? rewardAlias))
				{
					reward.VoiceAliasName = rewardAlias;
				}

				_rewardRepo.Upsert(reward);
				detail?.Report($"{sbReward.Name} ({sbReward.Cost} pts)");
				count++;
			}
			return count;
		}

		private static readonly Dictionary<string, string> SbEngineIdMap = new(StringComparer.OrdinalIgnoreCase)
		{
			["uberduck"] = EngineIds.UberDuck,
			["elevenlabs"] = EngineIds.ElevenLabs,
			["ttsmonster"] = EngineIds.TtsMonster,
			["azure"] = EngineIds.Azure,
			["amazon"] = EngineIds.AmazonPolly,
			["amazonpolly"] = EngineIds.AmazonPolly,
			["google"] = EngineIds.GoogleCloud,
			["googlecloud"] = EngineIds.GoogleCloud,
			["ibmwatson"] = EngineIds.IbmWatson,
			["ibm"] = EngineIds.IbmWatson,
			["watson"] = EngineIds.IbmWatson,
			["acapela"] = EngineIds.Acapela,
			["cereproc"] = EngineIds.CereProc,
			["cerevoice"] = EngineIds.CereProc,
		};

		private int ImportEngineConfigs(SbTextToSpeech tts, MigrationData? migration, IProgress<string>? detail)
		{
			int count = 0;
			foreach ((string? sbKey, JsonElement configElement) in tts.EngineConfig)
			{
				if (migration?.EngineConfigs.TryGetValue(sbKey, out MigrationEngineConfig? migCfg) == true)
				{
					JsonObject obj = [];
					foreach ((string? targetField, string? sourceField) in migCfg.FieldMap)
					{
						if (configElement.TryGetProperty(sourceField, out JsonElement val))
						{
							obj[targetField] = val.GetString();
						}
					}

					EngineConfig existing = _db.EngineConfigs.FindOne(c => c.EngineId == migCfg.TargetEngineId);
					EngineConfig cfg = existing ?? new EngineConfig { EngineId = migCfg.TargetEngineId };
					cfg.Enabled = true;
					cfg.ConfigJson = obj.ToJsonString();
					_ = _db.EngineConfigs.Upsert(cfg);
					detail?.Report($"{migCfg.TargetEngineId} (migrated from {sbKey})");
					count++;
					continue;
				}

				if (!SbEngineIdMap.TryGetValue(sbKey, out string? engineId))
				{
					continue;
				}

				(string? configJson, string? warning) = TranslateEngineConfig(engineId, configElement);
				if (warning != null)
				{
					detail?.Report($"Skipped {engineId}: {warning}");
					continue;
				}

				bool enabled = tts.EnabledEngines.Contains(sbKey, StringComparer.OrdinalIgnoreCase);

				EngineConfig existing2 = _db.EngineConfigs.FindOne(c => c.EngineId == engineId);
				EngineConfig config = existing2 ?? new EngineConfig { EngineId = engineId };
				config.Enabled = enabled;
				config.ConfigJson = configJson;
				_ = _db.EngineConfigs.Upsert(config);
				detail?.Report($"{engineId} ({(enabled ? "enabled" : "disabled")})");
				count++;
			}
			return count;
		}

		private static (string configJson, string? warning) TranslateEngineConfig(string engineId, STJ.JsonElement src)
		{
			string Str(string key)
			{
				return src.TryGetProperty(key, out JsonElement v) ? v.GetString() ?? string.Empty : string.Empty;
			}

			if (engineId == EngineIds.UberDuck)
			{
				return (STJ.JsonSerializer.Serialize(new { apiKey = Str("clientId"), apiSecret = Str("secretKey") }), null);
			}

			if (engineId == EngineIds.AmazonPolly)
			{
				return (STJ.JsonSerializer.Serialize(new
				{
					accessKey = Str("accessKeyId"),
					secretKey = Str("secretAccessKey"),
					region = Str("region") is { Length: > 0 } r ? r : "us-east-1",
				}), null);
			}

			if (engineId == EngineIds.Azure)
			{
				return (STJ.JsonSerializer.Serialize(new
				{
					subscriptionKey = Str("subscriptionKey"),
					region = Str("serviceRegion") is { Length: > 0 } r ? r : Str("region"),
				}), null);
			}

			if (engineId == EngineIds.CereProc)
			{
				return (STJ.JsonSerializer.Serialize(new
				{
					username = Str("email") is { Length: > 0 } e ? e : Str("username"),
					password = Str("password"),
				}), null);
			}

			if (engineId == EngineIds.GoogleCloud)
			{
				return (STJ.JsonSerializer.Serialize(new
				{
					serviceAccountJsonPath = Str("credentialsFile") is { Length: > 0 } f ? f : Str("serviceAccountJsonPath"),
				}), null);
			}

			if (engineId == EngineIds.IbmWatson)
			{
				return (STJ.JsonSerializer.Serialize(new
				{
					envFilePath = Str("credentialsFile") is { Length: > 0 } f ? f : Str("envFilePath"),
				}), null);
			}

			if (engineId == EngineIds.TtsMonster)
			{
				string userId = Str("userId");
				string key = Str("key") is { Length: > 0 } k ? k : Str("apiKey") is { Length: > 0 } ak ? ak : Str("overlayKey");
				if (!string.IsNullOrEmpty(userId) && !string.IsNullOrEmpty(key))
				{
					return (STJ.JsonSerializer.Serialize(new { overlayUrl = $"https://tts.monster/overlay/{userId}/{key}" }), null);
				}

				string overlayUrl = Str("overlayUrl");
				if (!string.IsNullOrEmpty(overlayUrl))
				{
					return (STJ.JsonSerializer.Serialize(new { overlayUrl }), null);
				}

				string apiToken = Str("apiToken");
				if (!string.IsNullOrEmpty(apiToken))
				{
					return (STJ.JsonSerializer.Serialize(new { apiToken }), null);
				}

				return (string.Empty, "TTS Monster credentials not found in SpeakerBot settings - paste your overlay URL manually in engine settings");
			}

			return (src.GetRawText(), null);
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private bool ImportTwitchAuth(string authDbPath, List<string> warnings, IProgress<string>? detail)
		{
			if (!File.Exists(authDbPath))
			{
				detail?.Report("auth.db not found, skipping");
				return false;
			}

			try
			{
				using LiteDatabase authDb = new($"Filename={authDbPath};ReadOnly=true");
				foreach (string? colName in authDb.GetCollectionNames())
				{
					BsonDocument doc = authDb.GetCollection(colName).FindOne(Query.All());
					if (doc == null)
					{
						continue;
					}

					string accessToken = GetStr(doc, "accessToken") ?? GetStr(doc, "AccessToken") ?? string.Empty;
					string refreshToken = GetStr(doc, "refreshToken") ?? GetStr(doc, "RefreshToken") ?? string.Empty;
					string userId = GetStr(doc, "userId") ?? GetStr(doc, "UserId") ?? string.Empty;
					string login = GetStr(doc, "login") ?? GetStr(doc, "Login") ?? string.Empty;
					string displayName = GetStr(doc, "displayName") ?? GetStr(doc, "DisplayName") ?? string.Empty;
					string clientId = GetStr(doc, "clientId") ?? GetStr(doc, "ClientId") ?? string.Empty;

					if (string.IsNullOrEmpty(userId) && string.IsNullOrEmpty(login))
					{
						continue;
					}

					TwitchAccountInfo account = new()
					{
						AccessToken = accessToken,
						RefreshToken = refreshToken,
						UserId = userId,
						Login = login,
						DisplayName = displayName,
						ClientId = clientId,
					};
					_ = _db.TwitchAccounts.Upsert(account);
					detail?.Report($"Imported account: {displayName} ({login})");
					return true;
				}
			}
			catch
			{
				warnings.Add("Could not read Twitch authentication. Re-authenticate in the Accounts tab.");
			}

			return false;
		}

		private void ImportCustomCommands(SbSettings sb, Dictionary<string, string> aliasGuidToName, IProgress<string>? detail)
		{
			_ = _db.CustomCommands.DeleteAll();
			List<string> roles = SbPermissionsToRoles(sb.CustomCommands.Permissions);
			foreach (SbCustomCommand c in sb.CustomCommands.Commands)
			{
				if (string.IsNullOrWhiteSpace(c.Command))
				{
					continue;
				}

				_ = aliasGuidToName.TryGetValue(c.Voice, out string? aliasName);
				_ = _db.CustomCommands.Insert(new CustomCommand
				{
					Trigger = c.Command,
					VoiceAliasName = aliasName ?? string.Empty,
					AllowedRoles = [.. roles],
					Enabled = true,
				});
				detail?.Report(c.Command);
			}
		}

		private static List<string> SbPermissionsToRoles(int perms)
		{
			List<string> roles = [];
			if ((perms & 1) != 0)
			{
				roles.Add(UserRoles.Everyone);
			}

			if ((perms & 2) != 0)
			{
				roles.Add(UserRoles.Subscriber);
			}

			if ((perms & 4) != 0)
			{
				roles.Add(UserRoles.VIP);
			}

			if ((perms & 8) != 0)
			{
				roles.Add(UserRoles.Moderator);
			}

			if (roles.Count == 0)
			{
				roles.Add(UserRoles.Moderator);
			}

			return roles;
		}

		private void ImportReplacements(SbSettings sb, IProgress<string>? detail)
		{
			_ = _db.RegexReplacements.DeleteAll();
			int order = 0;
			foreach (SbReplacement r in sb.Replacements)
			{
				_ = _db.RegexReplacements.Insert(new RegexReplacement
				{
					Pattern = r.Pattern,
					Replacement = r.With,
					Enabled = r.Enabled,
					Order = order++,
				});
			}
			detail?.Report($"Imported {sb.Replacements.Count} replacements");
		}

		private void ImportBadWords(SbSettings sb, IProgress<string>? detail)
		{
			bool yeetAll = sb.BadWordFilter == 2;
			int nextOrder = _db.RegexReplacements.Count();
			foreach (string? w in sb.BadWords.Where(w => !string.IsNullOrWhiteSpace(w)))
			{
				_ = _db.RegexReplacements.Insert(new RegexReplacement
				{
					Pattern = w,
					Replacement = yeetAll ? string.Empty : "***",
					IsRegex = false,
					WholeWord = true,
					Mode = yeetAll ? "Skip" : "Replace",
					Enabled = true,
					Order = nextOrder++,
				});
			}
			detail?.Report($"Imported {sb.BadWords.Count} bad words ({(yeetAll ? "skip message" : "replace with ***")})");
		}

		private void ImportIgnoredVoicesProfiles(SbSettings sb, IProgress<string>? detail)
		{
			_ = _db.IgnoreProfiles.DeleteAll();
			foreach (SbIgnoredVoicesProfile p in sb.IgnoredVoicesProfiles)
			{
				List<string> voiceIds = [.. p.Voices.Select(SbIgnoredVoiceToId)];
				_ = _db.IgnoreProfiles.Insert(new IgnoreProfile
				{
					Name = string.IsNullOrEmpty(p.Name) ? "Default" : p.Name,
					ExcludedVoiceIds = voiceIds,
					ExcludedLocales = [.. p.Locales],
					IsActive = p.Id == sb.IgnoredVoicesProfile,
				});
			}
			detail?.Report($"Imported {sb.IgnoredVoicesProfiles.Count} ignored voice profiles");
		}

		[SuppressMessage("Globalization", "CA1308", Justification = "Engine names are matched against lowercase literals.")]
		private static string SbIgnoredVoiceToId(string sbVoice)
		{
			int open = sbVoice.LastIndexOf('(');
			int close = sbVoice.LastIndexOf(')');
			if (open <= 0 || close <= open)
			{
				return $"sapi5::{sbVoice}";
			}

			string name = sbVoice[..open].Trim();
			string sbEngine = sbVoice[(open + 1)..close].Trim();
			string engineId = sbEngine.ToLowerInvariant() switch
			{
				"sapi5" => EngineIds.Sapi5,
				"uberduck" => EngineIds.UberDuck,
				"elevenlabs" => EngineIds.ElevenLabs,
				"elevenlabs.io" => EngineIds.ElevenLabs,
				"tts.monster" => EngineIds.TtsMonster,
				"amazon" => EngineIds.AmazonPolly,
				"google" => EngineIds.GoogleCloud,
				"azure" => EngineIds.Azure,
				"ibm" => EngineIds.IbmWatson,
				"watson" => EngineIds.IbmWatson,
				"cereproc" => EngineIds.CereProc,
				_ => EngineIds.Sapi5,
			};
			return $"{engineId}::{name}";
		}

		private void ImportSettings(SbSettings sb, Dictionary<string, string> aliasGuidToName)
		{
			AppSettings s = _settingsRepo.GetSettings();

			s.Enabled = sb.SpeakingEnabled;
			s.Mode = sb.SayEverything ? TtsModes.Everything : TtsModes.Command;
			s.SayUsername = sb.SayUserName;
			s.SayUsernamePrefix = sb.UserSaidPostfix;
			s.OnlySayUsernameIfDifferent = sb.SayUsernameLastDifferent;
			s.ReplaceNameWithNickname = sb.SwapNameWithNickname;
			s.StickyRandomVoice = sb.StickyRandomVoice;
			s.ApplicationVolume = Math.Clamp((int)Math.Round(sb.Volume * 100), 0, 100);
			s.SaveTts = sb.SaveAudio;
			s.SaveTtsFolder = sb.AudioFolder;
			s.StripTwitchEmotes = sb.IgnoreTwitchEmotes;
			s.StripBttvEmotes = sb.IgnoreBttvEmotes;
			s.StripFfzEmotes = sb.IgnoreFfzEmotes;
			s.StripSevenTvEmotes = sb.Ignore7TvEmotes;
			s.StripTwemoji = sb.IgnoreTwemojiEmotes;
			s.StripCheermotes = sb.IgnoreCheerEmotes;
			s.AllowFirstEmote = sb.AllowFirstEmote;
			s.AllowedEmotes = sb.AllowedEmotes;
			s.NotAllowedText = sb.NotAllowedText;
			s.UrlFilterMode = sb.UrlFilter switch { 1 => "Strip", 2 => "Block", _ => "Disabled" };
			s.MaxWords = sb.MaxWords;
			s.SilenceCommandOutput = sb.SilenceCommandOutput;
			s.TtsCommands = sb.SpeakingCommands;
			s.IgnoredPrefixes = sb.IgnorePrefixes;
			s.UseHighlightVoice = sb.HighlightVoiceOverride;
			s.StopOnMessageDeleted = sb.StopAndSkipOnMessageDeleted;
			s.SkipOnMessageDeleted = sb.StopAndSkipOnMessageDeleted;
			s.StopOnUserTimedOut = sb.StopAndSkipOnTimeout;
			s.SkipOnUserTimedOut = sb.StopAndSkipOnTimeout;
			s.StopOnUserBanned = sb.StopAndSkipOnBan;
			s.SkipOnUserBanned = sb.StopAndSkipOnBan;
			s.EventsEnabled = sb.Events.Speak;
			s.MinimizeToTray = sb.WindowSettings.MinimizeToTray;
			s.ConfirmationOnClose = sb.WindowSettings.CloseConfirmation;
			s.LogLevel = sb.LogLevel switch { 0 => "Debug", 1 => "Info", 2 => "Warn", _ => "Error" };
			s.AllowEveryone = (sb.Permissions & 1) != 0;
			s.AllowSubscribers = (sb.Permissions & 2) != 0;
			s.AllowVIPs = (sb.Permissions & 4) != 0;
			s.AllowModerators = (sb.Permissions & 8) != 0;
			s.WebSocketServer.AutoStart = sb.Websockets.AutoStart;
			s.WebSocketServer.Address = sb.Websockets.Address;
			s.WebSocketServer.Port = sb.Websockets.Port;
			s.WebSocketServer.Endpoint = sb.Websockets.Endpoint;

			if (!string.IsNullOrEmpty(sb.InstanceName))
			{
				s.InstanceName = sb.InstanceName;
			}

			if (!string.IsNullOrEmpty(sb.DefaultVoice) && aliasGuidToName.TryGetValue(sb.DefaultVoice, out string? defaultAlias))
			{
				s.DefaultVoiceAlias = defaultAlias;
			}

			if (!string.IsNullOrEmpty(sb.HighlightVoice) && aliasGuidToName.TryGetValue(sb.HighlightVoice, out string? highlightAlias))
			{
				s.HighlightVoiceAlias = highlightAlias;
			}

			_settingsRepo.SaveSettings(s);
		}

		private static string MapRole(int role)
		{
			return role switch
			{
				4 => UserRoles.Broadcaster,
				3 => UserRoles.Moderator,
				2 => UserRoles.VIP,
				1 => UserRoles.Everyone,
				_ => UserRoles.Everyone,
			};
		}

		private static bool GetEventEnabled(SbEventsSettings e, string eventType)
		{
			return eventType switch
			{
				EventTypes.Follow => e.Follows,
				EventTypes.Sub => e.Subscriptions,
				EventTypes.Resub => e.Subscriptions,
				EventTypes.GiftSub => e.Subscriptions,
				EventTypes.GiftBomb => e.GiftBomb,
				EventTypes.Raid => e.Raids,
				EventTypes.Cheer => e.Cheers,
				EventTypes.ChannelPoint => e.ChannelPoints,
				EventTypes.HypeTrain => e.HypeTrain,
				EventTypes.Goal => e.CommunityGoal,
				_ => false,
			};
		}

		private static string ConvertTemplate(string template)
		{
			string t = template
				.Replace("%viewers%", "%amount%", StringComparison.Ordinal)
				.Replace("%gifts%", "%gift%", StringComparison.Ordinal)
				.Replace("%subtier%", "%tier%", StringComparison.Ordinal)
				.Replace("%product%", "%title%", StringComparison.Ordinal)
				.Replace("%totalgifts%", "%gift%", StringComparison.Ordinal);
			return t;
		}

		[SuppressMessage("Globalization", "CA1308", Justification = "Engine names are matched against lowercase literals.")]
		private static (string engineId, string voiceId) ParseVoiceName(string name)
		{
			if (string.IsNullOrWhiteSpace(name))
			{
				return (EngineIds.Sapi5, string.Empty);
			}

			string engineId = name.ToLowerInvariant() switch
			{
				var n when n.StartsWith("uberduck", StringComparison.CurrentCulture) => EngineIds.UberDuck,
				var n when n.StartsWith("elevenlabs", StringComparison.CurrentCulture) => EngineIds.ElevenLabs,
				var n when n.StartsWith("tts.monster", StringComparison.CurrentCulture) || n.StartsWith("ttsmonster", StringComparison.CurrentCulture) || n.StartsWith("tts monster", StringComparison.CurrentCulture) => EngineIds.TtsMonster,
				var n when n.StartsWith("amazon", StringComparison.CurrentCulture) => EngineIds.AmazonPolly,
				var n when n.StartsWith("google", StringComparison.CurrentCulture) => EngineIds.GoogleCloud,
				var n when n.StartsWith("azure", StringComparison.CurrentCulture) => EngineIds.Azure,
				var n when n.StartsWith("ibm", StringComparison.CurrentCulture) || n.StartsWith("watson", StringComparison.CurrentCulture) => EngineIds.IbmWatson,
				var n when n.StartsWith("acapela", StringComparison.CurrentCulture) => EngineIds.Acapela,
				var n when n.StartsWith("cereproc", StringComparison.CurrentCulture) => EngineIds.CereProc,
				_ => EngineIds.Sapi5,
			};

			int dashIdx = name.IndexOf(" - ", StringComparison.Ordinal);
			string raw = dashIdx >= 0 ? name[(dashIdx + 3)..].Trim() : name.Trim();

			string voiceId = engineId switch
			{
				EngineIds.AmazonPolly => ExtractPollyVoiceId(raw),
				EngineIds.Azure => ExtractAzureShortName(raw),
				EngineIds.IbmWatson => raw.Split(" - ")[0].Trim(),
				EngineIds.GoogleCloud => ExtractGoogleVoiceId(raw),
				EngineIds.CereProc => raw.Split(" - ")[0].Trim(),
				EngineIds.ElevenLabs => raw.LastIndexOf('(') is > 0 and var p ? raw[..p].Trim() : raw,
				EngineIds.UberDuck => ExtractUberDuckDisplayName(name),
				_ => raw,
			};

			return (engineId, voiceId);
		}

		private static string ExtractUberDuckDisplayName(string fullName)
		{
			string[] parts = fullName.Split(" - ");
			return parts.Length >= 3 ? parts[2].Trim() : (parts.Length >= 2 ? parts[1].Trim() : fullName.Trim());
		}

		private static string ExtractPollyVoiceId(string raw)
		{
			int lastDash = raw.LastIndexOf(" - ", StringComparison.Ordinal);
			string segment = lastDash >= 0 ? raw[(lastDash + 3)..] : raw;
			int paren = segment.IndexOf(" (", StringComparison.Ordinal);
			return (paren >= 0 ? segment[..paren] : segment).Trim();
		}

		private static string ExtractAzureShortName(string raw)
		{
			int open = raw.LastIndexOf('(');
			int close = raw.LastIndexOf(')');
			return open < 0 || close <= open ? raw : raw[(open + 1)..close].Replace(", ", "-", StringComparison.Ordinal).Trim();
		}

		private static string ExtractGoogleVoiceId(string raw)
		{
			int lastDash = raw.LastIndexOf(" - ", StringComparison.Ordinal);
			string voiceName = lastDash >= 0 ? raw[..lastDash].Trim() : raw.Trim();
			string locale = voiceName.Length >= 5 ? voiceName[..5] : "en-US";
			return $"{voiceName}|{locale}";
		}

		private static readonly Dictionary<string, string> ElevenLabsModelMap = new(StringComparer.OrdinalIgnoreCase)
		{
			["v3"] = "eleven_v3",
			["turbo v2.5"] = "eleven_turbo_v2_5",
			["turbo v2"] = "eleven_turbo_v2",
			["flash v2.5"] = "eleven_flash_v2_5",
			["flash v2"] = "eleven_flash_v2",
			["multilingual v2"] = "eleven_multilingual_v2",
			["multilingual v1"] = "eleven_multilingual_v1",
			["english v1"] = "eleven_monolingual_v1",
		};

		private static string? ParseElevenLabsModel(string sbVoiceName)
		{
			int open = sbVoiceName.LastIndexOf('(');
			int close = sbVoiceName.LastIndexOf(')');
			if (open < 0 || close <= open)
			{
				return null;
			}

			string label = sbVoiceName[(open + 1)..close];
			return ElevenLabsModelMap.TryGetValue(label, out string? id) ? id : null;
		}

		private static string? GetStr(BsonDocument doc, string key)
		{
			return doc.ContainsKey(key) && !doc[key].IsNull ? doc[key].AsString : null;
		}
	}
}
