using System.Diagnostics;
using OpenSpeaker.Integrations.Twitch.TwitchEventArgs;
using OpenSpeaker.Models;
using OpenSpeaker.Tests.Infrastructure;
using Xunit;

namespace OpenSpeaker.Tests.Scenarios
{
	public sealed class ChatSpamScenarioTests
	{
		private static readonly TimeSpan Wait = TimeSpan.FromSeconds(20);

		private static List<ChatMessageEventArgs> BuildSpam(TestRig rig, int filteredCount, int validEvery, out List<string> validTexts)
		{
			List<ChatMessageEventArgs> messages = [];
			validTexts = [];
			string[] kinds = ["prefix", "slash", "emote", "reply-prefix", "link-only"];
			for (int i = 0; i < filteredCount; i++)
			{
				string user = "spammer" + (i % 150);
				string kind = kinds[i % kinds.Length];
				ChatMessageEventArgs msg = kind switch
				{
					"prefix" => rig.Message(user, "!gamble all " + i),
					"slash" => rig.Message(user, "/me dances " + i),
					"emote" => rig.Message(user, "Kappa Kappa PogChamp", x => x.Emotes = ["Kappa", "PogChamp"]),
					"reply-prefix" => rig.Message(user, "@someone !points", x => x.IsReply = true),
					_ => rig.Message(user, "https://example.invalid/" + i),
				};
				messages.Add(msg);

				if (i % validEvery == 0)
				{
					string text = "real message number " + messages.Count;
					validTexts.Add(text);
					messages.Add(rig.Message("viewer" + (i % 7), text));
				}
			}

			return messages;
		}

		[Fact]
		public async Task FilteredSpam_NeverReachesTheEngineAndValidMessagesStillPlay()
		{
			using TestRig rig = new(s =>
			{
				s.SayUsername = false;
				s.UrlFilterMode = "Strip";
			});
			List<ChatMessageEventArgs> messages = BuildSpam(rig, 1000, 100, out List<string> valid);

			Stopwatch sw = Stopwatch.StartNew();
			foreach (ChatMessageEventArgs m in messages)
			{
				rig.Send(m);
			}

			await rig.DrainChatAsync(Wait);
			TimeSpan chatTime = sw.Elapsed;
			await TestRig.WaitUntilAsync(() => rig.Completed.Count == valid.Count, Wait, "all valid messages are spoken");

			Assert.Empty(rig.Sync.Errors);
			Assert.Equal(valid.OrderBy(v => v, StringComparer.Ordinal), rig.Queued.Select(q => q.Text).OrderBy(v => v, StringComparer.Ordinal));
			Assert.Equal(valid.Count, rig.Engine.Calls.Count);
			Assert.True(chatTime < TimeSpan.FromSeconds(10), $"1000 filtered messages took {chatTime.TotalSeconds:0.0}s to process");
		}

		[Fact]
		public async Task FilteredSpamFromManyThreads_DoesNotDelayValidSpeech()
		{
			using TestRig rig = new(s =>
			{
				s.SayUsername = false;
				s.UrlFilterMode = "Strip";
			});
			List<ChatMessageEventArgs> messages = BuildSpam(rig, 2000, 250, out List<string> valid);

			Stopwatch sw = Stopwatch.StartNew();
			rig.SendParallel(messages);
			await TestRig.WaitUntilAsync(() => rig.Completed.Count >= valid.Count, Wait, "valid messages spoken during parallel spam");
			TimeSpan total = sw.Elapsed;
			await rig.DrainChatAsync(Wait);

			Assert.Empty(rig.Sync.Errors);
			Assert.Equal(valid.OrderBy(v => v, StringComparer.Ordinal), rig.Queued.Select(q => q.Text).OrderBy(v => v, StringComparer.Ordinal));
			Assert.Equal(valid.Count, rig.Engine.Calls.Count);
			Assert.True(total < TimeSpan.FromSeconds(15), $"valid speech took {total.TotalSeconds:0.0}s under spam");
		}

		[Fact]
		public async Task SpamWhileSomethingIsPlaying_DoesNotBlockTheNextItem()
		{
			using TestRig rig = new(s => s.SayUsername = false);
			rig.Playback.Duration = TimeSpan.FromMilliseconds(300);

			rig.Send(rig.Message("viewer", "first real"));
			await TestRig.WaitUntilAsync(() => rig.Playing.Count == 1, Wait, "first starts");

			Task spam = Task.Run(() =>
			{
				List<ChatMessageEventArgs> burst = [.. Enumerable.Range(0, 1500).Select(i => rig.Message("spam" + (i % 300), "!cmd " + i))];
				rig.SendParallel(burst);
			});
			rig.Send(rig.Message("viewer2", "second real"));

			Stopwatch sw = Stopwatch.StartNew();
			await TestRig.WaitUntilAsync(() => rig.Completed.Any(c => c.Text == "second real"), Wait, "second message plays during spam");
			await spam;
			await rig.DrainChatAsync(Wait);

			Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5), $"second message waited {sw.Elapsed.TotalSeconds:0.0}s");
			Assert.Empty(rig.Sync.Errors);
		}

		[Fact]
		public async Task IgnoredUserSpam_IsDropped()
		{
			using TestRig rig = new(s => s.SayUsername = false);
			rig.Users.Upsert(new UserRecord { TwitchId = "id-troll", Username = "troll", IsIgnored = true });

			for (int i = 0; i < 200; i++)
			{
				rig.Send(rig.Message("troll", "annoying " + i));
			}

			rig.Send(rig.Message("viewer", "normal"));
			await rig.DrainChatAsync(Wait);
			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 1, Wait, "normal plays");

			Assert.Equal(["normal"], rig.Queued.Select(q => q.Text));
			Assert.Empty(rig.Sync.Errors);
		}

		[Fact]
		public async Task Cooldown_SequentialBurstFromOneUser_OnlyFirstSpeaks()
		{
			using TestRig rig = new(s =>
			{
				s.SayUsername = false;
				s.CooldownSeconds = 60;
			});

			for (int i = 0; i < 10; i++)
			{
				rig.Send(rig.Message("burst", "hello " + i));
				await rig.DrainChatAsync(Wait);
			}

			Assert.Single(rig.Queued);
		}

		[Fact]
		public async Task Cooldown_ConcurrentBurstFromOneUser_OnlyFirstSpeaks()
		{
			using TestRig rig = new(s =>
			{
				s.SayUsername = false;
				s.CooldownSeconds = 60;
			});
			rig.Queue.Pause();

			List<ChatMessageEventArgs> burst = [.. Enumerable.Range(0, 40).Select(i => rig.Message("burst", "hello " + i))];
			for (int round = 0; round < 5; round++)
			{
				rig.SendParallel(burst);
			}

			await rig.DrainChatAsync(Wait);
			Assert.Single(rig.Queued);
		}

		[Fact]
		public async Task ChatOrder_MessagesArrivingInOrder_AreQueuedInOrder()
		{
			using TestRig rig = new(s => s.SayUsername = false);
			rig.Queue.Pause();
			List<string> expected = [];
			for (int i = 0; i < 60; i++)
			{
				string text = "line " + i;
				expected.Add(text);
				rig.Send(rig.Message("user" + (i % 12), text));
			}

			await rig.DrainChatAsync(Wait);
			Assert.Equal(expected, rig.Queued.Select(q => q.Text));
		}

		[Fact]
		public async Task MessageDeleted_SkipsThatUsersQueuedItems()
		{
			using TestRig rig = new(s =>
			{
				s.SayUsername = false;
				s.SkipOnMessageDeleted = true;
			});
			rig.Queue.Pause();
			rig.Send(rig.Message("viewer", "hold"));
			await rig.DrainChatAsync(Wait);
			rig.Send(rig.Message("baduser", "something bad"));
			await rig.DrainChatAsync(Wait);
			rig.Send(rig.Message("viewer", "fine"));
			await rig.DrainChatAsync(Wait);

			rig.Twitch.RaiseDeleted(new MessageDeletedEventArgs { UserId = "id-baduser", Username = "baduser" });
			rig.Queue.Resume();

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 2, Wait, "remaining play");
			await Task.Delay(200);
			Assert.DoesNotContain(rig.Completed, c => c.Username == "baduser");
		}

		[Fact]
		public async Task CommandMode_NotAllowedReplyFailing_DoesNotEscapeTheChatHandler()
		{
			using TestRig rig = new(s =>
			{
				s.Mode = TtsModes.Command;
				s.AllowEveryone = false;
				s.NotAllowedText = "you can't use tts";
			});
			rig.Twitch.SendFailure = new InvalidOperationException("helix unreachable");

			rig.Send(rig.Message("pleb", "!tts let me speak"));
			await rig.DrainChatAsync(Wait);

			Assert.Empty(rig.Sync.Errors);
		}

		[Fact]
		public async Task SlowChatReplies_ToSpam_DoNotDelayRealMessages()
		{
			using TestRig rig = new(s =>
			{
				s.Mode = TtsModes.Command;
				s.AllowEveryone = false;
				s.NotAllowedText = "you can't use tts";
			});
			rig.Twitch.SendDelay = TimeSpan.FromSeconds(5);
			_ = await rig.UserService.GetOrCreateAsync("id-vip", "vip");
			await rig.UserService.SetForcedAsync("vip", true);
			rig.Queue.Pause();

			for (int i = 0; i < 30; i++)
			{
				rig.Send(rig.Message("pleb" + i, "!tts let me speak"));
			}

			rig.Send(rig.Message("vip", "!tts real message"));

			await TestRig.WaitUntilAsync(() => rig.Queued.Any(q => q.Text.Contains("real message", StringComparison.Ordinal)), TimeSpan.FromSeconds(2), "real message was held up behind slow replies");
		}

		[Fact]
		public async Task OnlySayUsernameIfDifferent_InterleavedUsers()
		{
			using TestRig rig = new(s => s.OnlySayUsernameIfDifferent = true);
			rig.Queue.Pause();
			rig.Send(rig.Message("alice", "one"));
			await rig.DrainChatAsync(Wait);
			rig.Send(rig.Message("alice", "two"));
			await rig.DrainChatAsync(Wait);
			rig.Send(rig.Message("bob", "three"));
			await rig.DrainChatAsync(Wait);

			Assert.Equal(["alice said one", "two", "bob said three"], rig.Queued.Select(q => q.Text));
		}

		[Fact]
		public async Task ReplyWithIgnoredPrefix_IsDroppedInEverythingMode()
		{
			using TestRig rig = new(s => s.SayUsername = false);
			rig.Send(rig.Message("viewer", "@bot !command", x => x.IsReply = true));
			rig.Send(rig.Message("viewer", "@bot hello there", x => x.IsReply = true));
			await rig.DrainChatAsync(Wait);

			Assert.Equal(["@bot hello there"], rig.Queued.Select(q => q.Text));
		}

		[Fact]
		public async Task CommandMode_SpeaksTextAfterCommandOnly()
		{
			using TestRig rig = new(s =>
			{
				s.Mode = TtsModes.Command;
				s.SayUsername = false;
			});
			rig.Queue.Pause();
			rig.Send(rig.Message("viewer", "just chatting"));
			rig.Send(rig.Message("viewer", "!tts hello world"));
			rig.Send(rig.Message("viewer", "!say second"));
			rig.Send(rig.Message("viewer", "!tts"));
			await rig.DrainChatAsync(Wait);

			Assert.Equal(["hello world", "second"], rig.Queued.Select(q => q.Text).OrderBy(t => t, StringComparer.Ordinal));
		}
	}
}
