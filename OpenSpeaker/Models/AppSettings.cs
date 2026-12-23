using LiteDB;
namespace OpenSpeaker.Models
{
	internal sealed class AppSettings
	{
		[BsonId]
		public int Id { get; set; } = 1;

		public string InstanceId { get; set; } = Guid.NewGuid().ToString();
		public string InstanceName { get; set; } = "OpenSpeaker";
		public bool Enabled { get; set; } = true;
		public string LogLevel { get; set; } = "Info";

		public string AudioOutputDeviceId { get; set; } = string.Empty;
		public int ApplicationVolume { get; set; } = 100;
		public bool SaveTts { get; set; }
		public string SaveTtsFolder { get; set; } = string.Empty;

		public string DefaultVoiceAlias { get; set; } = "Default";
		public string HighlightVoiceAlias { get; set; } = string.Empty;
		public bool UseHighlightVoice { get; set; }

		public string Mode { get; set; } = TtsModes.Everything;
		public bool SayUsername { get; set; } = true;
		public string SayUsernamePrefix { get; set; } = "said";
		public bool StickyRandomVoice { get; set; }
		public bool OnlySayUsernameIfDifferent { get; set; }
		public bool ReplaceNameWithNickname { get; set; } = true;
		public bool StopOnMessageDeleted { get; set; } = true;
		public bool SkipOnMessageDeleted { get; set; }
		public bool StopOnUserTimedOut { get; set; } = true;
		public bool SkipOnUserTimedOut { get; set; }
		public bool StopOnUserBanned { get; set; } = true;
		public bool SkipOnUserBanned { get; set; }
		public bool SilenceCommandOutput { get; set; }

		public bool AllowModerators { get; set; } = true;
		public bool AllowSubscribers { get; set; } = true;
		public bool AllowVIPs { get; set; } = true;
		public bool AllowRegulars { get; set; } = true;
		public bool AllowEveryone { get; set; } = true;

		public bool StripTwitchEmotes { get; set; } = true;
		public bool StripBttvEmotes { get; set; } = true;
		public bool StripFfzEmotes { get; set; } = true;
		public bool StripSevenTvEmotes { get; set; } = true;
		public bool StripCheermotes { get; set; } = true;
		public bool StripTwemoji { get; set; }
		public bool AllowFirstEmote { get; set; }

		public List<string> TtsCommands { get; set; } = ["!tts", "!say"];
		public string BuiltInCommandName { get; set; } = "!tts";
		public List<BuiltInCommandConfig> BuiltInCommands { get; set; } = [];
		public List<string> IgnoredPrefixes { get; set; } = ["!", "/"];

		public bool EventsEnabled { get; set; } = true;
		public string GlobalEventVoiceAlias { get; set; } = string.Empty;

		public WebSocketServerSettings WebSocketServer { get; set; } = new();
		public EventsWebSocketServerSettings EventsWebSocketServer { get; set; } = new();
		public UdpServerSettings UdpServer { get; set; } = new();
		public double WindowLeft { get; set; } = 100;
		public double WindowTop { get; set; } = 100;
		public double WindowWidth { get; set; } = 900;
		public double WindowHeight { get; set; } = 700;

		public int CooldownSeconds { get; set; }
		public int MaxWords { get; set; }
		public int MaxChars { get; set; }
		public bool WordLimitSymbolsAsSpaces { get; set; }
		public string WordLimitSymbols { get; set; } = "-_";
		public string NotAllowedText { get; set; } = "You're not cool enough to have a voice";
		public string UrlFilterMode { get; set; } = "Disabled";

		public bool MinimizeToTray { get; set; }
		public bool ConfirmationOnClose { get; set; }

		public string Language { get; set; } = "English";
		public string Theme { get; set; } = "Dark";
		public bool ShowTooltips { get; set; } = true;
		public bool DisableAudioOutput { get; set; }
		public bool SimultaneousMode { get; set; }
		public string QueueMode { get; set; } = QueueModes.Sequential;
		public int SynthesisTimeoutSeconds { get; set; } = 30;

		public List<string> AllowedEmotes { get; set; } = [];

		public string LastSeenVersion { get; set; } = string.Empty;
	}
}
