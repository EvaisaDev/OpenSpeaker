using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Twitch.TwitchEventArgs;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Chat;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Processing.Text;
using OpenSpeaker.Services;
using OpenSpeaker.Services.Users;
using OpenSpeaker.Speech.TTS;
using OpenSpeaker.Tests.Fakes;

namespace OpenSpeaker.Tests.Infrastructure
{
	internal sealed class TestRig : IDisposable
	{
		private readonly string _dir;
		private int _messageCounter;

		public DatabaseContext Db { get; }
		public SettingsRepository Settings { get; }
		public UserRepository Users { get; }
		public VoiceAliasRepository Aliases { get; }
		public VoiceSwitchRepository Switches { get; }
		public RegexReplacementRepository Regexes { get; }
		public WordDictionaryRepository Dictionary { get; }
		public CustomCommandRepository CustomCommands { get; }
		public FakeLogger Logger { get; } = new();
		public FakeTtsEngine Engine { get; } = new();
		public PlaybackLog Playback { get; } = new();
		public FakeAudioPlayer SharedPlayer { get; }
		public FakeTwitchService Twitch { get; } = new();
		public TtsEngineRegistry Registry { get; }
		public UserService UserService { get; }
		public TtsQueueService Queue { get; }
		public EmoteStripper Emotes { get; } = new();
		public MessageSanitizer Sanitizer { get; }
		public VoiceSwitchParser SwitchParser { get; }
		public SayEverythingHandler SayEverything { get; }
		public ChatService Chat { get; }
		public TrackingSyncContext Sync { get; } = new();

		public ConcurrentQueue<TtsQueueItem> Queued { get; } = new();
		public ConcurrentQueue<TtsQueueItem> Started { get; } = new();
		public ConcurrentQueue<TtsQueueItem> Playing { get; } = new();
		public ConcurrentQueue<TtsQueueItem> Completed { get; } = new();

		public TestRig(Action<AppSettings>? configure = null)
		{
			_dir = Path.Combine(Path.GetTempPath(), "OpenSpeakerTests", Guid.NewGuid().ToString("N"));
			_ = Directory.CreateDirectory(_dir);
			Db = new DatabaseContext(Path.Combine(_dir, "test.db"));
			Settings = new SettingsRepository(Db);
			Settings.Update(s =>
			{
				s.SaveTts = false;
				s.SynthesisTimeoutSeconds = 5;
				configure?.Invoke(s);
			});

			Users = new UserRepository(Db);
			Aliases = new VoiceAliasRepository(Db);
			Switches = new VoiceSwitchRepository(Db);
			Regexes = new RegexReplacementRepository(Db);
			Dictionary = new WordDictionaryRepository(Db);
			CustomCommands = new CustomCommandRepository(Db);

			Registry = new TtsEngineRegistry(Db, null, Logger);
			InstallFakeEngine();

			UserService = new UserService(Users);
			VoiceResolver resolver = new(Registry, Aliases);
			SharedPlayer = new FakeAudioPlayer(Playback);
			PlaybackCoordinator coordinator = new(SharedPlayer);
			SwitchParser = new VoiceSwitchParser(Switches);
			WordDictionaryApplier dictionary = new(Dictionary);
			TtsSynthesizer synthesizer = new(resolver, Settings, UserService, null, Logger, SwitchParser, dictionary);
			Queue = new TtsQueueService(synthesizer, coordinator, () => new FakeAudioPlayer(Playback), Settings, null, Logger);
			Queue.ItemQueued += (_, e) => Queued.Enqueue(e.Item);
			Queue.ItemStarted += (_, e) => Started.Enqueue(e.Item);
			Queue.ItemPlaying += (_, e) => Playing.Enqueue(e.Item);
			Queue.ItemCompleted += (_, e) => Completed.Enqueue(e.Item);

			Sanitizer = new MessageSanitizer(Emotes, Settings, Regexes, Logger);
			VoicePool pool = new(Registry, Db, Logger);
			BuiltInCommandHandler builtIn = new(Settings, Queue, UserService, Users, Registry, CustomCommands, Twitch, pool);
			WordDictionaryCommandHandler dictionaryCommands = new(Dictionary, Settings, Twitch);
			CustomCommandHandler custom = new(CustomCommands, Queue);
			SayEverything = new SayEverythingHandler(Settings, UserService, Sanitizer, Queue, pool, Twitch, null, Logger, SwitchParser);
			Chat = new ChatService(Twitch, builtIn, custom, dictionaryCommands, SayEverything, UserService, Settings, Queue, null, Logger);
		}

		private void InstallFakeEngine()
		{
			FieldInfo field = typeof(TtsEngineRegistry).GetField("_engines", BindingFlags.NonPublic | BindingFlags.Instance)
				?? throw new InvalidOperationException("TtsEngineRegistry._engines not found");
			Dictionary<string, ITtsEngine> engines = (Dictionary<string, ITtsEngine>)field.GetValue(Registry)!;
			foreach (ITtsEngine existing in engines.Values)
			{
				existing.Dispose();
			}

			engines.Clear();
			engines[EngineIds.Sapi5] = Engine;
		}

		public ChatMessageEventArgs Message(string user, string text, Action<ChatMessageExtras>? extras = null)
		{
			ChatMessageExtras x = new();
			extras?.Invoke(x);
			_ = Interlocked.Increment(ref _messageCounter);
			return new ChatMessageEventArgs
			{
				UserId = "id-" + user,
				Username = user,
				DisplayName = user,
				Message = text,
				Roles = [UserRoles.Everyone],
				IsReply = x.IsReply,
				IsSubscriber = x.IsSubscriber,
				MessageEmotes = x.Emotes,
			};
		}

		public void Send(ChatMessageEventArgs e)
		{
			Sync.Invoke(() => Twitch.RaiseChat(e));
		}

		public void SendParallel(IReadOnlyList<ChatMessageEventArgs> messages)
		{
			_ = Parallel.ForEach(messages, new ParallelOptions { MaxDegreeOfParallelism = 16 }, Send);
		}

		public async Task DrainChatAsync(TimeSpan timeout)
		{
			await WaitUntilAsync(() => Sync.Pending == 0 && Chat.PendingWork == 0, timeout, "chat handlers did not finish").ConfigureAwait(false);
		}

		public static async Task WaitUntilAsync(Func<bool> condition, TimeSpan timeout, string because)
		{
			Stopwatch sw = Stopwatch.StartNew();
			while (!condition())
			{
				if (sw.Elapsed > timeout)
				{
					throw new TimeoutException($"Timed out after {timeout.TotalSeconds:0.#}s: {because}");
				}

				await Task.Delay(10).ConfigureAwait(false);
			}
		}

		public static async Task<bool> StaysFalseAsync(Func<bool> condition, TimeSpan window)
		{
			Stopwatch sw = Stopwatch.StartNew();
			while (sw.Elapsed < window)
			{
				if (condition())
				{
					return false;
				}

				await Task.Delay(10).ConfigureAwait(false);
			}

			return true;
		}

		public TtsQueueItem Enqueue(string text, string user = "viewer")
		{
			TtsQueueItem item = new() { Text = text, UserId = "id-" + user, Username = user, VoiceAliasName = "Default" };
			Queue.Enqueue(item);
			return item;
		}

		public void Dispose()
		{
			Queue.Dispose();
			Registry.Dispose();
			Db.Dispose();
			try
			{
				Directory.Delete(_dir, true);
			}
			catch (IOException)
			{
			}
			catch (UnauthorizedAccessException)
			{
			}
		}
	}

	internal sealed class ChatMessageExtras
	{
		public bool IsReply { get; set; }
		public bool IsSubscriber { get; set; }
		public IReadOnlyList<string> Emotes { get; set; } = [];
	}
}
