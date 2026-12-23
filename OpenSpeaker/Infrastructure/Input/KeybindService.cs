using OpenSpeaker.Infrastructure.Logging;
namespace OpenSpeaker.Infrastructure.Input
{
	internal sealed class KeybindService : IDisposable
	{
		private readonly GlobalKeyboardHook _hook;
		private readonly object _lock = new();
		private readonly HashSet<int> _live = [];
		private readonly List<KeyEvent> _scratch = [];

		private HashSet<int> _startState = [];
		private HashSet<int> _endState = [];
		private KeyEvent[] _events = [];
		private volatile bool _resyncRequested;

		public KeybindService(IAppLogger? logger = null)
		{
			_hook = new GlobalKeyboardHook(logger);
			_hook.Reinstalled += () => _resyncRequested = true;
		}

		public bool IsInstalled => _hook.IsInstalled;

		public void Install()
		{
			_hook.Install();
		}

		public void Tick()
		{
			_hook.EnsureInstalled();

			if (_resyncRequested)
			{
				_resyncRequested = false;
				_live.Clear();
			}

			_scratch.Clear();
			_scratch.AddRange(_hook.DrainEvents());

			HashSet<int> start = [.. _live];
			foreach (KeyEvent e in _scratch)
			{
				_ = e.IsDown ? _live.Add(e.VirtualKey) : _live.Remove(e.VirtualKey);
			}

			AppendSyntheticReleases();

			HashSet<int> end = [.. _live];
			KeyEvent[] events = _scratch.Count == 0 ? [] : [.. _scratch];

			lock (_lock)
			{
				_startState = start;
				_endState = end;
				_events = events;
			}
		}

		private void AppendSyntheticReleases()
		{
			if (_live.Count == 0)
			{
				return;
			}

			List<int>? stuck = null;
			foreach (int vk in _live)
			{
				if (GlobalKeyboardHook.IsPhysicallyDown(vk))
				{
					continue;
				}

				(stuck ??= []).Add(vk);
			}
			if (stuck is null)
			{
				return;
			}

			foreach (int vk in stuck)
			{
				_ = _live.Remove(vk);
				_scratch.Add(new KeyEvent(vk, false));
			}
		}

		public bool IsHeld(KeyChord chord)
		{
			if (chord.IsEmpty)
			{
				return false;
			}

			lock (_lock)
			{
				return chord.IsSatisfiedBy(_endState);
			}
		}

		public bool WasPressed(KeyChord chord)
		{
			return HasTransitionTo(chord, true);
		}

		public bool WasReleased(KeyChord chord)
		{
			return HasTransitionTo(chord, false);
		}

		private bool HasTransitionTo(KeyChord chord, bool target)
		{
			if (chord.IsEmpty)
			{
				return false;
			}

			HashSet<int> state;
			KeyEvent[] events;
			lock (_lock)
			{
				if (_events.Length == 0)
				{
					return false;
				}

				state = [.. _startState];
				events = _events;
			}

			bool satisfied = chord.IsSatisfiedBy(state);
			foreach (KeyEvent e in events)
			{
				bool changed = e.IsDown ? state.Add(e.VirtualKey) : state.Remove(e.VirtualKey);
				if (!changed)
				{
					continue;
				}

				bool now = chord.IsSatisfiedBy(state);
				if (now == satisfied)
				{
					continue;
				}

				satisfied = now;
				if (now == target)
				{
					return true;
				}
			}
			return false;
		}

		public void Dispose()
		{
			_hook.Dispose();
		}
	}
}
