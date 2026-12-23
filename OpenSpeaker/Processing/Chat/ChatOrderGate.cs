namespace OpenSpeaker.Processing.Chat
{
	internal sealed class ChatOrderGate
	{
		private readonly object _lock = new();
		private Task _tail = Task.CompletedTask;

		public Task Tail
		{
			get
			{
				lock (_lock)
				{
					return _tail;
				}
			}
		}

		public ChatOrderTicket Take()
		{
			TaskCompletionSource done = new(TaskCreationOptions.RunContinuationsAsynchronously);
			lock (_lock)
			{
				Task previous = _tail;
				_tail = done.Task;
				return new ChatOrderTicket(previous, done);
			}
		}
	}

	internal sealed class ChatOrderTicket(Task previous, TaskCompletionSource done)
	{
		private readonly Task _previous = previous;
		private readonly TaskCompletionSource _done = done;

		public async Task WaitTurnAsync(TimeSpan timeout)
		{
			using CancellationTokenSource cts = new();
			Task delay = Task.Delay(timeout, cts.Token);
			_ = await Task.WhenAny(_previous, delay).ConfigureAwait(true);
			await cts.CancelAsync().ConfigureAwait(true);
		}

		public void Complete(TimeSpan timeout)
		{
			if (_previous.IsCompleted)
			{
				_ = _done.TrySetResult();
				return;
			}

			_ = CompleteAfterPreviousAsync(timeout);
		}

		private async Task CompleteAfterPreviousAsync(TimeSpan timeout)
		{
			await WaitTurnAsync(timeout).ConfigureAwait(false);
			_ = _done.TrySetResult();
		}
	}
}
