using System.Diagnostics;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Text;
using OpenSpeaker.Services.Users;
using OpenSpeaker.Tests.Infrastructure;
using Xunit;

namespace OpenSpeaker.Tests.Scenarios
{
	public sealed class TextPipelineTests
	{
		private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

		[Theory]
		[InlineData("@user hello", "hello")]
		[InlineData("@user", "")]
		[InlineData("@user    spaced", "spaced")]
		[InlineData("no mention", "no mention")]
		[InlineData("", "")]
		public void MentionStripper_Cases(string input, string expected)
		{
			Assert.Equal(expected, MentionStripper.StripLeadingMention(input));
		}

		[Theory]
		[InlineData("!cmd", true)]
		[InlineData("/me waves", true)]
		[InlineData("hello !cmd", false)]
		[InlineData("", false)]
		public void PrefixChecker_Cases(string input, bool expected)
		{
			Assert.Equal(expected, PrefixChecker.StartsWithIgnoredPrefix(input, ["!", "/"]));
		}

		[Fact]
		public void PrefixChecker_EmptyPrefixInListIsIgnored()
		{
			Assert.False(PrefixChecker.StartsWithIgnoredPrefix("hello", ["", "!"]));
		}

		[Fact]
		public void EmoteStripper_EmoteOnlyMessageBecomesEmpty()
		{
			EmoteStripper stripper = new();
			string result = stripper.Strip("Kappa PogChamp Kappa", true, true, true, true, true, true, false, null, ["Kappa", "PogChamp"]);
			Assert.Equal(string.Empty, result);
		}

		[Fact]
		public void EmoteStripper_AllowFirstKeepsOnlyOne()
		{
			EmoteStripper stripper = new();
			string result = stripper.Strip("Kappa hi Kappa", true, false, false, false, false, false, true, null, ["Kappa"]);
			Assert.Equal("Kappa hi", result);
		}

		[Fact]
		public void EmoteStripper_ThirdPartyEmotesAreStripped()
		{
			EmoteStripper stripper = new();
			stripper.SetBttvEmotes(["catJAM"]);
			stripper.SetSevenTvEmotes(["peepoHappy"]);
			string result = stripper.Strip("catJAM hello peepoHappy", true, true, true, true, true, true, false);
			Assert.Equal("hello", result);
		}

		[Fact]
		public void EmoteStripper_TwemojiRemoved()
		{
			EmoteStripper stripper = new();
			string result = stripper.Strip("hi \U0001F600\U0001F600", false, false, false, false, false, true, false);
			Assert.Equal("hi", result);
		}

		[Fact]
		public void RegexReplacer_CatastrophicPatternTimesOutAndLeavesMessageIntact()
		{
			RegexReplacement evil = new() { Pattern = "^(a+)+$", Replacement = "x", IsRegex = true };
			string input = new string('a', 40) + "!";
			Stopwatch sw = Stopwatch.StartNew();
			string result = RegexReplacer.ApplySingle(input, evil);
			Assert.Equal(input, result);
			Assert.True(sw.Elapsed < TimeSpan.FromSeconds(3), $"took {sw.Elapsed.TotalSeconds:0.0}s");
		}

		[Fact]
		public void RegexReplacer_InvalidPatternLeavesMessageIntact()
		{
			RegexReplacement broken = new() { Pattern = "([unclosed", Replacement = "x", IsRegex = true };
			Assert.Equal("hello", RegexReplacer.ApplySingle("hello", broken));
		}

		[Fact]
		public void RegexReplacer_SkipModeEmptiesMatchingMessage()
		{
			RegexReplacement skip = new() { Pattern = "badword", Mode = "Skip", IsRegex = false };
			Assert.Equal(string.Empty, RegexReplacer.ApplySingle("this has BADWORD in it", skip));
			Assert.Equal("clean", RegexReplacer.ApplySingle("clean", skip));
		}

		[Fact]
		public void RegexReplacer_WholeWordDoesNotTouchSubstrings()
		{
			RegexReplacement r = new() { Pattern = "ass", Replacement = "butt", IsRegex = false, WholeWord = true };
			Assert.Equal("class butt", RegexReplacer.ApplySingle("class ass", r));
		}

		[Fact]
		public void RegexReplacer_PlainReplaceWithNullReplacementDoesNotThrow()
		{
			RegexReplacement r = new() { Pattern = "x", IsRegex = false };
			r.Replacement = null!;
			Exception? ex = Record.Exception(() => RegexReplacer.ApplySingle("axb", r));
			Assert.Null(ex);
		}

		[Fact]
		public void WordDictionary_ReplacesWholeWordsCaseInsensitively()
		{
			List<WordDictionaryEntry> entries = [new WordDictionaryEntry { Word = "gg", Replacement = "good game", Enabled = true }];
			Assert.Equal("good game everyone, eggs", WordDictionaryApplier.Apply("GG everyone, eggs", null, entries));
		}

		[Fact]
		public void WordDictionary_SpecialCharacterWord()
		{
			List<WordDictionaryEntry> entries = [new WordDictionaryEntry { Word = "c++", Replacement = "c plus plus", Enabled = true }];
			Assert.Equal("I like c plus plus", WordDictionaryApplier.Apply("I like c++", null, entries));
		}

		[Fact]
		public void VoiceSwitch_SplitsIntoSegments()
		{
			List<VoiceSwitch> switches = [new VoiceSwitch { Marker = "#robot", AliasName = "Robot" }];
			List<VoiceSwitchSegment> segments = VoiceSwitchParser.Split("hello #robot beep boop", "viewer", switches);
			Assert.Equal(2, segments.Count);
			Assert.Equal((null, "hello"), (segments[0].AliasName, segments[0].Text));
			Assert.Equal(("Robot", "beep boop"), (segments[1].AliasName, segments[1].Text));
		}

		[Fact]
		public void PermissionChecker_IgnoredBeatsEverything()
		{
			UserRecord user = new() { IsIgnored = true, IsForced = true };
			Assert.False(PermissionChecker.CanSpeak(user, [UserRoles.Broadcaster], new AppSettings()));
		}

		[Fact]
		public void PermissionChecker_SubOnlyMode()
		{
			AppSettings settings = new() { AllowEveryone = false, AllowSubscribers = true };
			Assert.True(PermissionChecker.CanSpeak(new UserRecord(), [UserRoles.Subscriber], settings));
			Assert.False(PermissionChecker.CanSpeak(new UserRecord(), [UserRoles.Everyone], settings));
		}

		[Fact]
		public async Task Sanitizer_MaxCharsCuttingAVoiceSwitchPlaceholder_DoesNotLeakIntoSpeech()
		{
			using TestRig rig = new(s =>
			{
				s.SayUsername = false;
				s.MaxChars = 20;
			});
			rig.Switches.Insert(new VoiceSwitch { Marker = "#b", AliasName = "Default" });
			rig.Queue.Pause();

			rig.Send(rig.Message("viewer", "aaaa bbbb cccc #b dddd"));
			await rig.DrainChatAsync(Wait);

			TtsQueueItem item = Assert.Single(rig.Queued);
			Assert.DoesNotContain("vswm", item.Text, StringComparison.OrdinalIgnoreCase);
		}

		[Fact]
		public async Task Sanitizer_RegexFilterTouchingDigits_DoesNotBreakVoiceSwitchPlaceholder()
		{
			using TestRig rig = new(s => s.SayUsername = false);
			rig.Switches.Insert(new VoiceSwitch { Marker = "#b", AliasName = "Default" });
			rig.Regexes.Insert(new RegexReplacement { Pattern = @"\d+", Replacement = "", IsRegex = true });
			rig.Queue.Pause();

			rig.Send(rig.Message("viewer", "hello #b there 123"));
			await rig.DrainChatAsync(Wait);

			TtsQueueItem item = Assert.Single(rig.Queued);
			Assert.DoesNotContain("vswm", item.Text, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("#b", item.Text, StringComparison.Ordinal);
		}

		[Fact]
		public async Task VoiceSwitchOnlyMessage_DoesNotEnqueueSilentItem()
		{
			using TestRig rig = new(s => s.SayUsername = false);
			rig.Switches.Insert(new VoiceSwitch { Marker = "#b", AliasName = "Default" });

			rig.Send(rig.Message("viewer", "#b"));
			await rig.DrainChatAsync(Wait);
			await Task.Delay(300);

			Assert.Equal(0, rig.Engine.Calls.Count(c => c.Length == 0));
		}
	}
}
