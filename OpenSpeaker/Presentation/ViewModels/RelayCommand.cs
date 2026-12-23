using System.Windows.Input;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class RelayCommand(Action<object?> execute, Func<object?, bool>? canExecute = null) : ICommand
	{
		private readonly Action<object?> _execute = execute;
		private readonly Func<object?, bool>? _canExecute = canExecute;

		public RelayCommand(Action execute, Func<bool>? canExecute = null)
			: this(_ => execute(), canExecute == null ? null : _ => canExecute())
		{ }

		public event EventHandler? CanExecuteChanged
		{
			add => CommandManager.RequerySuggested += value;
			remove => CommandManager.RequerySuggested -= value;
		}

		public bool CanExecute(object? parameter)
		{
			return _canExecute?.Invoke(parameter) ?? true;
		}

		public void Execute(object? parameter)
		{
			_execute(parameter);
		}
	}

	internal sealed class AsyncRelayCommand(Func<object?, Task> execute, Func<object?, bool>? canExecute = null) : ICommand
	{
		private readonly Func<object?, Task> _execute = execute;
		private readonly Func<object?, bool>? _canExecute = canExecute;
		private bool _isExecuting;

		public AsyncRelayCommand(Func<Task> execute, Func<bool>? canExecute = null)
			: this(_ => execute(), canExecute == null ? null : _ => canExecute())
		{ }

		public event EventHandler? CanExecuteChanged
		{
			add => CommandManager.RequerySuggested += value;
			remove => CommandManager.RequerySuggested -= value;
		}

		public bool CanExecute(object? parameter)
		{
			return !_isExecuting && (_canExecute?.Invoke(parameter) ?? true);
		}

		public async void Execute(object? parameter)
		{
			_isExecuting = true;
			CommandManager.InvalidateRequerySuggested();
			try { await _execute(parameter).ConfigureAwait(true); }
			finally
			{
				_isExecuting = false;
				CommandManager.InvalidateRequerySuggested();
			}
		}
	}
}
