using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;
using OpenSpeaker.Integrations.Api;
using OpenSpeaker.Speech.Audio;
using OpenSpeaker.Processing.Chat;
using OpenSpeaker.Data;
using OpenSpeaker.Processing.Events;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Infrastructure.Input;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Services;
using OpenSpeaker.Integrations.Sync;
using OpenSpeaker.Processing.Text;
using OpenSpeaker.Speech.TTS;
using OpenSpeaker.Integrations.Twitch;
using OpenSpeaker.Services.Users;
using System.IO;
namespace OpenSpeaker.Core
{
	internal sealed class AppBootstrapper : IDisposable
	{
		public IAppLogger Logger { get; }
		public DatabaseContext Database { get; }
		public SettingsRepository SettingsRepo { get; }
		public UserRepository UserRepo { get; }
		public VoiceAliasRepository AliasRepo { get; }
		public EventConfigRepository EventConfigRepo { get; }
		public CustomCommandRepository CustomCommandRepo { get; }
		public RegexReplacementRepository RegexReplacementRepo { get; }
		public VoiceSwitchRepository VoiceSwitchRepo { get; }
		public WordDictionaryRepository WordDictionaryRepo { get; }
		public ChannelRewardRepository ChannelRewardRepo { get; }
		public KeybindService Keybinds { get; }
		public ExtensionManager Extensions { get; }
		public TtsEngineRegistry EngineRegistry { get; }
		public AudioDeviceEnumerator DeviceEnumerator { get; }
		public ITtsQueue Queue { get; }
		public ITtsOrchestrator Orchestrator { get; }
		public ITwitchService Twitch { get; }
		public TwitchAuthService TwitchAuth { get; }
		public EmoteCacheService EmoteCache { get; }
		public UserService UserService { get; }
		public WebSocketServer WsServer { get; }
		public EventsWebSocketServer EventsWsServer { get; }
		public UdpServer UdpServer { get; }
		public VoiceGateService VoiceGate { get; }
		public EmoteStripper EmoteStripper { get; }
		public VoicePool VoicePool { get; }
		public VoiceResolver Resolver { get; }
		public NetworkSyncService NetworkSync { get; }

		private readonly TtsQueueService _queueService;
		private readonly DatabaseMigration _migration;
		private readonly NAudioPlayer _soundClipPlayer;

		[SuppressMessage("Reliability", "CA2000", Justification = "Ownership passes to PlaybackCoordinator.")]
		public AppBootstrapper(string? dbPath = null)
		{
			string appDir = AppDomain.CurrentDomain.BaseDirectory;
			string logsDir = Path.Combine(appDir, "logs");

			Database = new DatabaseContext(dbPath ?? Path.Combine(appDir, Constants.DatabaseFileName));

			_migration = new DatabaseMigration(Database);
			_migration.Run();

			SettingsRepo = new SettingsRepository(Database);
			string logLevel = SettingsRepo.GetSettings().LogLevel;
			Logger = new AppLogger(logsDir, logLevel);
			UserRepo = new UserRepository(Database);
			AliasRepo = new VoiceAliasRepository(Database);
			AliasRepo.EnsureDefaultAlias(OpenSpeaker.Speech.TTS.Engines.Sapi5Engine.GetDefaultVoiceName());
			EventConfigRepo = new EventConfigRepository(Database);
			CustomCommandRepo = new CustomCommandRepository(Database);
			RegexReplacementRepo = new RegexReplacementRepository(Database);
			VoiceSwitchRepo = new VoiceSwitchRepository(Database);
			WordDictionaryRepo = new WordDictionaryRepository(Database);
			ChannelRewardRepo = new ChannelRewardRepository(Database);
			DeviceEnumerator = new AudioDeviceEnumerator(Logger);

			Keybinds = new KeybindService(Logger);
			Extensions = new ExtensionManager(Database, Keybinds, Logger);
			EngineRegistry = new TtsEngineRegistry(Database, Extensions, Logger);
			NAudioPlayer audioPlayer = new();
			_soundClipPlayer = new NAudioPlayer();

			UserService = new UserService(UserRepo);

			VoiceResolver voiceResolver = new(EngineRegistry, AliasRepo);
			Resolver = voiceResolver;
			PlaybackCoordinator playbackCoordinator = new(audioPlayer);
			VoiceSwitchParser switchParser = new(VoiceSwitchRepo);
			WordDictionaryApplier wordDictionary = new(WordDictionaryRepo);
			TtsSynthesizer synthesizer = new(voiceResolver, SettingsRepo, UserService, Extensions, Logger, switchParser, wordDictionary);
			_queueService = new TtsQueueService(synthesizer, playbackCoordinator, () => new NAudioPlayer(), SettingsRepo, Extensions, Logger);
			Queue = _queueService;

			EmoteStripper = new EmoteStripper();
			MessageSanitizer sanitizer = new(EmoteStripper, SettingsRepo, RegexReplacementRepo, Logger);

			TwitchAuth = new TwitchAuthService(Database, Logger);
			EmoteCacheService emoteCache = new(TwitchAuth, EmoteStripper, Logger);
			EmoteCache = emoteCache;
			TwitchEventSubService twitchService = new(TwitchAuth, emoteCache, Logger);
			Twitch = twitchService;
			Extensions.SetChatSender(msg => Twitch.SendChatMessageAsync(msg));
			Extensions.SetTimeoutSender((userId, seconds, reason) => Twitch.TimeoutUserAsync(userId, seconds, reason));
			Extensions.SetSoundPlayer(async path =>
			{
				AudioData audio = await AudioFileLoader.LoadAsync(path).ConfigureAwait(true);
				if (audio.IsEmpty)
				{
					return;
				}

				AppSettings soundSettings = SettingsRepo.GetSettings();
				await _soundClipPlayer.PlayAsync(audio, soundSettings.AudioOutputDeviceId, soundSettings.ApplicationVolume).ConfigureAwait(true);
			});
			Extensions.SetGetPlayingQueueItems(() => [.. Queue.GetPlayingItems().Select(ToQueueEntryInfo)]);
			Extensions.SetGetQueuedItems(() => [.. Queue.GetQueuedItems().Select(ToQueueEntryInfo)]);
			Extensions.SetStopQueueItem(id => Queue.StopId(id));
			Extensions.SetRemoveQueueItem(id => Queue.RemoveId(id));

			EventProcessor eventProcessor = new(EventConfigRepo, Queue, SettingsRepo);
			EventDispatcher _ = new(Twitch, eventProcessor, Logger);

			VoicePool = new VoicePool(EngineRegistry, Database, Logger);
			VoicePool voicePool = VoicePool;

			BuiltInCommandHandler builtIn = new(SettingsRepo, Queue, UserService, UserRepo, EngineRegistry, CustomCommandRepo, Twitch, voicePool);
			WordDictionaryCommandHandler wordDictionaryCommands = new(WordDictionaryRepo, SettingsRepo, Twitch);
			CustomCommandHandler custom = new(CustomCommandRepo, Queue);
			SayEverythingHandler sayEverything = new(SettingsRepo, UserService, sanitizer, Queue, voicePool, Twitch, Extensions, Logger, switchParser);

			TtsOrchestrator orchestrator = new(Queue, SettingsRepo, sanitizer);
			Orchestrator = orchestrator;

			VoiceGateMonitor voiceGateMonitor = new();
			VoiceGate = new VoiceGateService(voiceGateMonitor, Queue, Database);

			ChatService chatService = new(Twitch, builtIn, custom, wordDictionaryCommands, sayEverything, UserService, SettingsRepo, Queue, Extensions, Logger);

			WebSocketCommandRouter wsRouter = new(Orchestrator, Queue, SettingsRepo, Database, VoiceGate, Extensions);
			WsServer = new WebSocketServer(wsRouter, SettingsRepo, Logger);
			wsRouter.Broadcast = WsServer.Broadcast;

			WebSocketCommandRouter eventsRouter = new(Orchestrator, Queue, SettingsRepo, Database, VoiceGate, Extensions, "OpenSpeaker", UpdateService.CurrentVersion);
			EventsWsServer = new EventsWebSocketServer(eventsRouter, SettingsRepo, Logger);
			eventsRouter.Broadcast = EventsWsServer.Broadcast;
			Extensions.SetWsBroadcaster(json =>
			{
				WsServer.Broadcast(json);
				EventsWsServer.Broadcast(json);
			});
			Queue.ItemPlaying += (_, e) => BroadcastUtteranceEvent("UtteranceStarted", e.Item);
			Queue.ItemCompleted += (_, e) => BroadcastUtteranceEvent("UtteranceFinished", e.Item);

			Queue.ItemQueued += (_, e) => BroadcastTtsLifecycleEvent("TextQueued", e.Item, null, TimeSpan.Zero);
			Queue.ItemSynthesized += (_, e) => BroadcastTtsLifecycleEvent("EngineProcessed", e.Item, e.OutputFilePath, e.Duration);
			Queue.ItemPlaying += (_, e) => BroadcastTtsLifecycleEvent("Playing", e.Item, e.OutputFilePath, e.Duration);
			Queue.ItemCompleted += (_, e) => BroadcastTtsLifecycleEvent("Finished", e.Item, e.OutputFilePath, e.Duration);

			UdpCommandRouter udpRouter = new(Orchestrator, Queue, UserService, SettingsRepo, VoiceGate);
			UdpServer = new UdpServer(udpRouter, Logger);

			NetworkSync = new NetworkSyncService(Database, SettingsRepo, Logger);
		}

		private static QueueEntryInfo ToQueueEntryInfo(TtsQueueItem item)
		{
			return new(item.SpeechId, item.Text, item.Username, item.UserId);
		}

		private void BroadcastUtteranceEvent(string type, TtsQueueItem item)
		{
			var payload = new
			{
				timeStamp = DateTime.Now.ToString("O"),
				@event = new { source = "Speaker", type },
				data = new { text = item.Text, username = item.Username, alias = item.VoiceAliasName }
			};
			EventsWsServer.Broadcast(JsonConvert.SerializeObject(payload));
		}

		private void BroadcastTtsLifecycleEvent(string type, TtsQueueItem item, string? filename, TimeSpan duration)
		{
			VoiceAlias? alias = AliasRepo.GetByName(item.VoiceAliasName);
			Dictionary<string, object?> data = [];
			if (!string.IsNullOrEmpty(filename) && (type == "EngineProcessed" || type == "Finished"))
			{
				data["filename"] = filename;
			}

			data["id"] = item.SpeechId;
			data["timestamp"] = item.QueuedAt.ToString("O");
			data["text"] = item.Text;
			data["engineName"] = alias?.EngineId ?? string.Empty;
			data["voiceName"] = alias?.VoiceId ?? string.Empty;
			data["pitch"] = 1.0;
			data["volume"] = (alias?.Volume ?? 100) / 100.0;
			data["rate"] = 0.0;
			data["duration"] = duration.TotalMilliseconds;

			var payload = new
			{
				timeStamp = DateTime.Now.ToString("O"),
				@event = new { source = "TextToSpeech", type },
				data
			};
			WsServer.Broadcast(JsonConvert.SerializeObject(payload));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		public async Task StartAsync()
		{
			AppSettings settings = SettingsRepo.GetSettings();

			Extensions.StartUpdateLoop();

			if (settings.WebSocketServer.AutoStart)
			{
				WsServer.Start();
				Logger.Info("WEBSOCKET :: Websocket Server Started");
			}

			if (settings.EventsWebSocketServer.AutoStart)
			{
				EventsWsServer.Start();
				Logger.Info("EVENTS WEBSOCKET :: Events WebSocket Server Started");
			}

			if (settings.UdpServer.AutoStart)
			{
				UdpServer.Start();
			}

			NetworkSync.Start();

			TwitchAuth.StartMaintenance();
			if (TwitchAuth.HasValidAccount())
			{
				try { await Twitch.ConnectAsync().ConfigureAwait(true); }
				catch (Exception ex) { Logger.Error("Failed to connect to Twitch", ex); }
			}
		}

		public async Task StopAsync()
		{
			TwitchAuth.StopMaintenance();
			await Twitch.DisconnectAsync().ConfigureAwait(true);
			WsServer.Stop();
			EventsWsServer.Stop();
			UdpServer.Stop();
			NetworkSync.Stop();
			VoiceGate.Deactivate();
		}

		public void Dispose()
		{
			_queueService.Dispose();
			_soundClipPlayer.Dispose();
			EngineRegistry.Dispose();
			Extensions.Dispose();
			Keybinds.Dispose();
			VoiceGate.Dispose();
			EventsWsServer.Dispose();
			NetworkSync.Dispose();
			Database.Dispose();
		}
	}
}
