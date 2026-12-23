using System.Collections.Concurrent;

namespace OpenSpeaker.Tests.Infrastructure
{
	internal sealed class TrackingSyncContext : SynchronizationContext
	{
		private int _pending;

		public ConcurrentQueue<Exception> Errors { get; } = new();
		public int Pending => Volatile.Read(ref _pending);

		public override void OperationStarted()
		{
			_ = Interlocked.Increment(ref _pending);
		}

		public override void OperationCompleted()
		{
			_ = Interlocked.Decrement(ref _pending);
		}

		public override void Post(SendOrPostCallback d, object? state)
		{
			_ = ThreadPool.UnsafeQueueUserWorkItem(_ => Run(d, state), null);
		}

		public override void Send(SendOrPostCallback d, object? state)
		{
			Run(d, state);
		}

		public override SynchronizationContext CreateCopy()
		{
			return this;
		}

		public void Invoke(Action action)
		{
			SynchronizationContext? previous = Current;
			SetSynchronizationContext(this);
			try
			{
				action();
			}
			catch (Exception ex)
			{
				Errors.Enqueue(ex);
			}
			finally
			{
				SetSynchronizationContext(previous);
			}
		}

		private void Run(SendOrPostCallback d, object? state)
		{
			SynchronizationContext? previous = Current;
			SetSynchronizationContext(this);
			try
			{
				d(state);
			}
			catch (Exception ex)
			{
				Errors.Enqueue(ex);
			}
			finally
			{
				SetSynchronizationContext(previous);
			}
		}
	}
}
