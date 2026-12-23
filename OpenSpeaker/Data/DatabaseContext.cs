using System.Diagnostics.CodeAnalysis;
using LiteDB;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Data
{
	internal sealed class DatabaseContext : IDisposable
	{
		private readonly LiteDatabase _db;
		private readonly object _gate = new();

		public DatabaseContext(string dbPath)
		{
			_db = new LiteDatabase(dbPath);
			Bootstrap();
		}

		[SuppressMessage("Globalization", "CA1304", Justification = "LiteDB translates this expression to LOWER().")]
		[SuppressMessage("Globalization", "CA1311", Justification = "LiteDB translates this expression to LOWER().")]
		private void Bootstrap()
		{
			ILiteCollection<AppSettings> settings = _db.GetCollection<AppSettings>("settings");
			if (settings.Count() == 0)
			{
				_ = settings.Insert(new AppSettings());
			}

			_ = _db.GetCollection<ExtensionData>("extensiondata").EnsureIndex(d => new { d.ExtensionId, d.Key }, unique: true);

			ILiteCollection<UserRecord> users = _db.GetCollection<UserRecord>("users");
			_ = users.EnsureIndex(u => u.TwitchId);
			_ = users.EnsureIndex(u => u.Username.ToLower());
		}

		private SynchronizedLiteCollection<T> Synchronized<T>(ILiteCollection<T> collection)
		{
			return new SynchronizedLiteCollection<T>(collection, _gate);
		}

		public ILiteCollection<T> Collection<T>(string name)
		{
			return Synchronized(_db.GetCollection<T>(name));
		}

		public ILiteCollection<AppSettings> Settings => Synchronized(_db.GetCollection<AppSettings>("settings"));
		public ILiteCollection<VoiceAlias> VoiceAliases => Synchronized(_db.GetCollection<VoiceAlias>("aliases"));
		public ILiteCollection<UserRecord> Users => Synchronized(_db.GetCollection<UserRecord>("users"));
		public ILiteCollection<EventConfig> Events => Synchronized(_db.GetCollection<EventConfig>("events"));
		public ILiteCollection<CustomCommand> CustomCommands => Synchronized(_db.GetCollection<CustomCommand>("customcommands"));
		public ILiteCollection<IgnoreProfile> IgnoreProfiles => Synchronized(_db.GetCollection<IgnoreProfile>("ignoreprofiles"));
		public ILiteCollection<VoiceGateProfile> VoiceGateProfiles => Synchronized(_db.GetCollection<VoiceGateProfile>("voicegateprofiles"));
		public ILiteCollection<BadWordEntry> BadWords => Synchronized(_db.GetCollection<BadWordEntry>("badwords"));
		public ILiteCollection<RegexReplacement> RegexReplacements => Synchronized(_db.GetCollection<RegexReplacement>("regexreplacements"));
		public ILiteCollection<VoiceSwitch> VoiceSwitches => Synchronized(_db.GetCollection<VoiceSwitch>("voiceswitches"));
		public ILiteCollection<WordDictionaryEntry> WordDictionary => Synchronized(_db.GetCollection<WordDictionaryEntry>("worddictionary"));
		public ILiteCollection<EngineConfig> EngineConfigs => Synchronized(_db.GetCollection<EngineConfig>("engineconfigs"));
		public ILiteCollection<TwitchAccountInfo> TwitchAccounts => Synchronized(_db.GetCollection<TwitchAccountInfo>("twitchaccounts"));
		public ILiteCollection<ChannelReward> ChannelRewards => Synchronized(_db.GetCollection<ChannelReward>("channelrewards"));
		public ILiteCollection<CustomApiDefinition> CustomApis => Synchronized(_db.GetCollection<CustomApiDefinition>("customapis"));
		public ILiteCollection<ExtensionConfig> ExtensionConfigs => Synchronized(_db.GetCollection<ExtensionConfig>("extensionconfigs"));
		public ILiteCollection<ExtensionSettings> ExtensionSettings => Synchronized(_db.GetCollection<ExtensionSettings>("extensionsettings"));
		public ILiteCollection<ExtensionData> ExtensionData => Synchronized(_db.GetCollection<ExtensionData>("extensiondata"));

		public ILiteCollection<BsonDocument> RawCollection(string name)
		{
			return Synchronized(_db.GetCollection<BsonDocument>(name));
		}

		public void DropCollection(string name)
		{
			lock (_gate)
			{
				_ = _db.DropCollection(name);
			}
		}
		public IReadOnlyList<string> GetCollectionNames()
		{
			lock (_gate)
			{
				return [.. _db.GetCollectionNames()];
			}
		}

		public void Dispose()
		{
			lock (_gate)
			{
				_db.Dispose();
			}
		}
	}
}
