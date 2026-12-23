using System.Collections.Concurrent;
using OpenSpeaker.Infrastructure.Logging;

namespace OpenSpeaker.Tests.Fakes
{
	internal sealed class FakeLogger : IAppLogger
	{
		public ConcurrentQueue<(string Level, string Message)> Entries { get; } = new();

		public event EventHandler<LogEventArgs>? LogMessage;

		public IEnumerable<string> Errors => Entries.Where(e => e.Level == "ERROR").Select(e => e.Message);

		public void Debug(string message)
		{
			Add("DEBUG", message);
		}

		public void Info(string message)
		{
			Add("INFO", message);
		}

		public void Warn(string message)
		{
			Add("WARN", message);
		}

		public void Error(string message, Exception? ex = null)
		{
			Add("ERROR", ex == null ? message : message + " " + ex.Message);
		}

		private void Add(string level, string message)
		{
			Entries.Enqueue((level, message));
			LogMessage?.Invoke(this, new LogEventArgs { Level = level, Message = message });
		}
	}
}
