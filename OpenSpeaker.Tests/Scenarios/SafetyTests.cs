using System.Net.Http;
using OpenSpeaker.Models;
using OpenSpeaker.Tests.Fakes;
using OpenSpeaker.Tests.Infrastructure;
using Xunit;

namespace OpenSpeaker.Tests.Scenarios
{
	public sealed class SafetyTests
	{
		[Fact]
		public void Registry_OnlyContainsTheFakeEngine()
		{
			using TestRig rig = new();
			Assert.Equal([EngineIds.Sapi5], rig.Registry.GetEnabledEngineIds());
			Assert.IsType<FakeTtsEngine>(rig.Registry.GetEngine(EngineIds.Sapi5));
			Assert.Empty(rig.Db.EngineConfigs.FindAll());
			Assert.Empty(rig.Db.CustomApis.FindAll());
		}

		[Fact]
		public async Task OutboundHttp_IsBlockedByTheDeadProxy()
		{
			using HttpClient client = new() { Timeout = TimeSpan.FromSeconds(5) };
			_ = await Assert.ThrowsAnyAsync<Exception>(() => client.GetAsync(new Uri("https://api.elevenlabs.io/v1/voices")));
		}
	}
}
