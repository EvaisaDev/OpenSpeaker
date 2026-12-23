namespace OpenSpeaker.Integrations.Sync
{
	internal sealed record SyncCategory(string Key, string LabelKey, string[] Collections)
	{
		public const string OtherKey = "other";

		public static readonly SyncCategory[] All =
		[
			new("settings", "Sync.Cat.Settings", ["settings"]),
			new("aliases", "Sync.Cat.VoiceAliases", ["aliases"]),
			new("users", "Sync.Cat.Users", ["users"]),
			new("events", "Sync.Cat.Events", ["events"]),
			new("commands", "Sync.Cat.Commands", ["customcommands"]),
			new("rewards", "Sync.Cat.Rewards", ["channelrewards"]),
			new("engines", "Sync.Cat.SpeechEngines", ["engineconfigs", "customapis"]),
			new("filters", "Sync.Cat.Filters", ["regexreplacements", "badwords", "voiceswitches", "worddictionary"]),
			new("ignoredvoices", "Sync.Cat.IgnoredVoices", ["ignoreprofiles"]),
			new("voicegate", "Sync.Cat.VoiceGate", ["voicegateprofiles"]),
			new("twitch", "Sync.Cat.TwitchAccounts", ["twitchaccounts"]),
			new("extensions", "Sync.Cat.Extensions", ["extensionconfigs", "extensionsettings", "extensiondata"]),
			new(OtherKey, "Sync.Cat.Other", []),
		];

		private static readonly HashSet<string> KnownCollections =
			new(All.SelectMany(c => c.Collections), StringComparer.OrdinalIgnoreCase);

		public static Func<string, bool> BuildFilter(IEnumerable<string> selectedKeys)
		{
			HashSet<string> keys = new(selectedKeys, StringComparer.OrdinalIgnoreCase);
			HashSet<string> collections = new(
				All.Where(c => keys.Contains(c.Key)).SelectMany(c => c.Collections),
				StringComparer.OrdinalIgnoreCase);
			bool includeOther = keys.Contains(OtherKey);
			return name => collections.Contains(name) || (includeOther && !KnownCollections.Contains(name));
		}
	}
}
