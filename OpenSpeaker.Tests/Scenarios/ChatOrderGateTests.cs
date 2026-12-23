using OpenSpeaker.Processing.Chat;
using Xunit;

namespace OpenSpeaker.Tests.Scenarios
{
	public sealed class ChatOrderGateTests
	{
		private static readonly TimeSpan Long = TimeSpan.FromSeconds(20);

		[Fact]
		public async Task MessageAfterAFilteredOne_StillWaitsForTheSlowMessageBeforeIt()
		{
			ChatOrderGate gate = new();
			ChatOrderTicket slow = gate.Take();
			ChatOrderTicket filtered = gate.Take();
			ChatOrderTicket normal = gate.Take();

			filtered.Complete(Long);
			Task turn = normal.WaitTurnAsync(Long);
			await Task.Delay(200);
			Assert.False(turn.IsCompleted);

			slow.Complete(Long);
			await turn.WaitAsync(TimeSpan.FromSeconds(5));
		}

		[Fact]
		public async Task Tail_IsNotCompleteWhileAnEarlierMessageIsStillPending()
		{
			ChatOrderGate gate = new();
			ChatOrderTicket slow = gate.Take();
			gate.Take().Complete(Long);

			await Task.Delay(200);
			Assert.False(gate.Tail.IsCompleted);

			slow.Complete(Long);
			await gate.Tail.WaitAsync(TimeSpan.FromSeconds(5));
		}

		[Fact]
		public async Task HungMessage_OnlyHoldsTheChainUntilTheTimeout()
		{
			ChatOrderGate gate = new();
			_ = gate.Take();
			gate.Take().Complete(TimeSpan.FromMilliseconds(100));

			await gate.Tail.WaitAsync(TimeSpan.FromSeconds(5));
		}
	}
}
