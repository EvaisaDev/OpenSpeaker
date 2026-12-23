using System.Diagnostics;
using OpenSpeaker.Models;
using OpenSpeaker.Speech.TTS;
using OpenSpeaker.Tests.Fakes;
using OpenSpeaker.Tests.Infrastructure;
using Xunit;

namespace OpenSpeaker.Tests.Scenarios
{
	public sealed class QueueScenarioTests
	{
		private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

		[Fact]
		public async Task Sequential_PlaysEveryItemInOrderOneAtATime()
		{
			using TestRig rig = new();
			for (int i = 0; i < 10; i++)
			{
				_ = rig.Enqueue("message " + i);
			}

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 10, Wait, "all items complete");

			Assert.Equal(Enumerable.Range(0, 10).Select(i => "message " + i), rig.Completed.Select(c => c.Text));
			Assert.Equal(10, rig.Playback.Count);
			Assert.Equal(1, rig.Playback.MaxConcurrent);
			Assert.Equal(1, rig.Engine.MaxConcurrent);
			Assert.Empty(rig.Logger.Errors);
		}

		[Fact]
		public async Task EngineThrowing_DoesNotStallFollowingItems()
		{
			using TestRig rig = new();
			rig.Engine.Behavior = text => text.Contains("boom", StringComparison.Ordinal)
				? throw new InvalidOperationException("engine exploded")
				: Task.FromResult(FakeTtsEngine.Silence(TimeSpan.FromMilliseconds(20)));

			_ = rig.Enqueue("first");
			_ = rig.Enqueue("boom");
			_ = rig.Enqueue("third");

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 3, Wait, "every item completes, failed one included");
			Assert.Equal(2, rig.Playback.Count);
		}

		[Fact]
		public async Task EngineReturningFaultedTask_DoesNotStallFollowingItems()
		{
			using TestRig rig = new();
			rig.Engine.Behavior = text => text == "bad"
				? Task.FromException<AudioData>(new HttpRequestExceptionStandIn("503"))
				: Task.FromResult(FakeTtsEngine.Silence(TimeSpan.FromMilliseconds(20)));

			_ = rig.Enqueue("bad");
			_ = rig.Enqueue("good");

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 2, Wait, "both complete");
			Assert.Equal(1, rig.Playback.Count);
		}

		[Fact]
		public async Task EngineReturningEmptyAudio_CompletesWithoutPlaying()
		{
			using TestRig rig = new();
			rig.Engine.Behavior = _ => Task.FromResult(AudioData.Empty);

			_ = rig.Enqueue("silent");
			_ = rig.Enqueue("also silent");

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 2, Wait, "empty items complete");
			Assert.Equal(0, rig.Playback.Count);
		}

		[Fact]
		public async Task HungEngine_IsAbandonedAfterTimeoutAndQueueMovesOn()
		{
			using TestRig rig = new(s => s.SynthesisTimeoutSeconds = 1);
			TaskCompletionSource<AudioData> never = new();
			rig.Engine.Behavior = text => text == "hang" ? never.Task : Task.FromResult(FakeTtsEngine.Silence(TimeSpan.FromMilliseconds(20)));

			Stopwatch sw = Stopwatch.StartNew();
			_ = rig.Enqueue("hang");
			_ = rig.Enqueue("after");

			await TestRig.WaitUntilAsync(() => rig.Completed.Any(c => c.Text == "after"), Wait, "item after the hung one plays");
			Assert.InRange(sw.Elapsed.TotalSeconds, 0.8, 4);
			Assert.Contains(rig.Logger.Errors, e => e.Contains("timed out", StringComparison.OrdinalIgnoreCase));
		}

		[Fact]
		public async Task ThrowingItemStartedSubscriber_DoesNotKillQueue()
		{
			using TestRig rig = new();
			rig.Queue.ItemStarted += (_, e) =>
			{
				if (e.Item.Text == "poison")
				{
					throw new InvalidOperationException("subscriber failed");
				}
			};

			_ = rig.Enqueue("poison");
			_ = rig.Enqueue("healthy");

			await TestRig.WaitUntilAsync(() => rig.Completed.Any(c => c.Text == "healthy"), Wait, "queue keeps going after a subscriber throws");
		}

		[Fact]
		public async Task ThrowingItemStartedSubscriber_StillReportsItemCompleted()
		{
			using TestRig rig = new();
			rig.Queue.ItemStarted += (_, e) =>
			{
				if (e.Item.Text == "poison")
				{
					throw new InvalidOperationException("subscriber failed");
				}
			};

			_ = rig.Enqueue("poison");
			_ = rig.Enqueue("healthy");

			await TestRig.WaitUntilAsync(() => rig.Completed.Any(c => c.Text == "healthy"), Wait, "healthy completes");
			Assert.Contains(rig.Completed, c => c.Text == "poison");
		}

		[Fact]
		public async Task Pause_HoldsItemsAndResume_ReleasesThem()
		{
			using TestRig rig = new();
			rig.Queue.Pause();
			_ = rig.Enqueue("held 1");
			_ = rig.Enqueue("held 2");

			Assert.True(await TestRig.StaysFalseAsync(() => rig.Playback.Count > 0, TimeSpan.FromMilliseconds(400)));

			rig.Queue.Resume();
			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 2, Wait, "items play after resume");
		}

		[Fact]
		public async Task Clear_DropsQueuedItemsStopsCurrentAndQueueStillWorks()
		{
			using TestRig rig = new();
			rig.Playback.Duration = TimeSpan.FromSeconds(5);
			_ = rig.Enqueue("long one");
			for (int i = 0; i < 5; i++)
			{
				_ = rig.Enqueue("queued " + i);
			}

			await TestRig.WaitUntilAsync(() => rig.Playing.Count == 1, Wait, "first item starts playing");
			Stopwatch sw = Stopwatch.StartNew();
			rig.Queue.Clear();
			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 6, Wait, "every dropped and stopped item reports completion");
			Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), "clear should stop the playing item promptly");

			rig.Playback.Duration = TimeSpan.FromMilliseconds(10);
			_ = rig.Enqueue("after clear");
			await TestRig.WaitUntilAsync(() => rig.Completed.Any(c => c.Text == "after clear"), Wait, "queue works after clear");
			Assert.Equal(2, rig.Playback.Count);
		}

		[Fact]
		public async Task HammeringClearWhileEnqueueing_NeverKillsTheLoop()
		{
			using TestRig rig = new();
			rig.Engine.Delay = TimeSpan.FromMilliseconds(1);
			rig.Playback.Duration = TimeSpan.FromMilliseconds(1);

			using CancellationTokenSource stop = new(TimeSpan.FromSeconds(2));
			Task producer = Task.Run(async () =>
			{
				int n = 0;
				while (!stop.IsCancellationRequested)
				{
					_ = rig.Enqueue("spam " + n++);
					if (n % 20 == 0)
					{
						await Task.Delay(1);
					}
				}
			});
			Task clearer = Task.Run(async () =>
			{
				while (!stop.IsCancellationRequested)
				{
					rig.Queue.Clear();
					await Task.Delay(1);
				}
			});
			await Task.WhenAll(producer, clearer);

			_ = rig.Enqueue("survivor");
			string errors = string.Join(" | ", rig.Logger.Errors.Distinct().Take(5));
			await TestRig.WaitUntilAsync(() => rig.Completed.Any(c => c.Text == "survivor"), Wait, $"queue still alive after clear storm (queued={rig.Queue.Count}, errors: {errors})");
		}

		[Fact]
		public async Task SkipUser_RemovesOnlyThatUsersQueuedItemsAndKeepsOrder()
		{
			using TestRig rig = new();
			rig.Queue.Pause();
			_ = rig.Enqueue("a1", "alice");
			_ = rig.Enqueue("b1", "bob");
			_ = rig.Enqueue("a2", "alice");
			_ = rig.Enqueue("c1", "carol");
			_ = rig.Enqueue("b2", "bob");

			rig.Queue.SkipUser("id-bob");
			rig.Queue.Resume();
			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 3, Wait, "remaining items play");
			Assert.Equal(["a1", "a2", "c1"], rig.Completed.Select(c => c.Text));
		}

		[Fact]
		public async Task SkipUser_WhileEnqueueingConcurrently_LosesNothingAndKeepsArrivalOrderOfOthers()
		{
			using TestRig rig = new();
			rig.Queue.Pause();
			for (int i = 0; i < 200; i++)
			{
				_ = rig.Enqueue("old " + i, i % 2 == 0 ? "spammer" : "viewer");
			}

			Task skipper = Task.Run(() =>
			{
				for (int i = 0; i < 50; i++)
				{
					rig.Queue.SkipUser("id-spammer");
				}
			});
			Task producer = Task.Run(() =>
			{
				for (int i = 0; i < 100; i++)
				{
					_ = rig.Enqueue("new " + i, "viewer");
				}
			});
			await Task.WhenAll(skipper, producer);

			List<string> remaining = [.. rig.Queue.GetQueuedItems().Where(i => i.Username == "viewer").Select(i => i.Text)];
			Assert.Equal(200, remaining.Count);
			List<string> expectedOrder = [.. Enumerable.Range(0, 200).Where(i => i % 2 == 1).Select(i => "old " + i), .. Enumerable.Range(0, 100).Select(i => "new " + i)];
			Assert.Equal(expectedOrder, remaining);
		}

		[Fact]
		public async Task Paused_NextItemIsStillVisibleAndSkippable()
		{
			using TestRig rig = new();
			rig.Queue.Pause();
			_ = rig.Enqueue("from troll", "troll");
			_ = rig.Enqueue("from viewer", "viewer");
			await Task.Delay(200);

			Assert.Equal(2, rig.Queue.GetQueuedItems().Count);
			rig.Queue.SkipUser("id-troll");
			rig.Queue.Resume();

			await TestRig.WaitUntilAsync(() => rig.Completed.Any(c => c.Text == "from viewer"), Wait, "viewer plays");
			await Task.Delay(200);
			Assert.DoesNotContain(rig.Completed, c => c.Text == "from troll");
		}

		[Fact]
		public async Task RemoveId_RemovesExactlyOneItem()
		{
			using TestRig rig = new();
			rig.Queue.Pause();
			_ = rig.Enqueue("keep 1");
			TtsQueueItem target = rig.Enqueue("remove me");
			_ = rig.Enqueue("keep 2");

			Assert.True(rig.Queue.RemoveId(target.SpeechId));
			Assert.False(rig.Queue.RemoveId(target.SpeechId));
			rig.Queue.Resume();

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 2, Wait, "remaining play");
			Assert.DoesNotContain(rig.Completed, c => c.Text == "remove me");
		}

		[Fact]
		public async Task Simultaneous_PlaysItemsInParallel()
		{
			using TestRig rig = new(s => s.QueueMode = QueueModes.Simultaneous);
			rig.Playback.Duration = TimeSpan.FromMilliseconds(500);
			for (int i = 0; i < 5; i++)
			{
				_ = rig.Enqueue("parallel " + i);
			}

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 5, Wait, "all complete");
			Assert.True(rig.Playback.MaxConcurrent > 1, $"expected overlap, max concurrent was {rig.Playback.MaxConcurrent}");
		}

		[Fact]
		public async Task PreGenerated_KeepsPlaybackOrderEvenWhenLaterItemsSynthesizeFaster()
		{
			using TestRig rig = new(s => s.QueueMode = QueueModes.PreGenerated);
			rig.Engine.Behavior = async text =>
			{
				await Task.Delay(text == "slow" ? 400 : 10).ConfigureAwait(false);
				return FakeTtsEngine.Silence(TimeSpan.FromMilliseconds(20));
			};

			_ = rig.Enqueue("slow");
			_ = rig.Enqueue("fast 1");
			_ = rig.Enqueue("fast 2");

			await TestRig.WaitUntilAsync(() => rig.Playing.Count == 3, Wait, "all play");
			Assert.Equal(["slow", "fast 1", "fast 2"], rig.Playing.Select(p => p.Text));
			Assert.True(rig.Engine.MaxConcurrent > 1, "pre-generation should overlap synthesis");
		}

		[Fact]
		public async Task PreGenerated_FailureInTheMiddleDoesNotBlockTheRest()
		{
			using TestRig rig = new(s => s.QueueMode = QueueModes.PreGenerated);
			rig.Engine.Behavior = text => text == "broken"
				? throw new InvalidOperationException("nope")
				: Task.FromResult(FakeTtsEngine.Silence(TimeSpan.FromMilliseconds(20)));

			_ = rig.Enqueue("one");
			_ = rig.Enqueue("broken");
			_ = rig.Enqueue("three");

			await TestRig.WaitUntilAsync(() => rig.Completed.Count == 3, Wait, "all complete");
			Assert.Equal(["one", "three"], rig.Playing.Select(p => p.Text));
		}

		[Fact]
		public async Task PreGenerated_ClearThenNewItemsStillPlay()
		{
			using TestRig rig = new(s => s.QueueMode = QueueModes.PreGenerated);
			rig.Playback.Duration = TimeSpan.FromSeconds(3);
			for (int i = 0; i < 4; i++)
			{
				_ = rig.Enqueue("pre " + i);
			}

			await TestRig.WaitUntilAsync(() => rig.Playing.Count == 1, Wait, "first plays");
			rig.Queue.Clear();
			rig.Playback.Duration = TimeSpan.FromMilliseconds(10);
			_ = rig.Enqueue("fresh");

			await TestRig.WaitUntilAsync(() => rig.Playing.Any(p => p.Text == "fresh"), Wait, "fresh item plays after clear");
			Assert.DoesNotContain(rig.Playing, p => p.Text is "pre 1" or "pre 2" or "pre 3");
		}

		[Fact]
		public async Task Dispose_WhilePaused_DoesNotThrow()
		{
			TestRig rig = new();
			rig.Queue.Pause();
			_ = rig.Enqueue("never");
			await Task.Delay(150);
			Exception? ex = Record.Exception(rig.Dispose);
			Assert.Null(ex);
		}

		private sealed class HttpRequestExceptionStandIn(string message) : Exception(message);
	}
}
