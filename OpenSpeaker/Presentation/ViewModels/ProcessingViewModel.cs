using System.Collections.ObjectModel;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class ProcessingItemViewModel
	{
		public string Display { get; init; } = string.Empty;
	}

	internal sealed class ProcessingViewModel : BaseViewModel
	{
		public ObservableCollection<ProcessingItemViewModel> QueueItems { get; } = [];
		public ObservableCollection<ProcessingItemViewModel> ProcessedItems { get; } = [];

		private ProcessingItemViewModel? _selectedProcessed;
		public ProcessingItemViewModel? SelectedProcessed
		{
			get => _selectedProcessed;
			set => SetField(ref _selectedProcessed, value);
		}

		public ProcessingViewModel(ITtsQueue queue)
		{
			queue.ItemStarted += (_, e) =>
			{
				_ = Application.Current?.Dispatcher.InvokeAsync(() =>
				{
					ProcessingItemViewModel vm = BuildDisplay(e.Item);
					QueueItems.Add(vm);
				});
			};

			queue.ItemCompleted += (_, e) =>
			{
				_ = Application.Current?.Dispatcher.InvokeAsync(() =>
				{
					ProcessingItemViewModel? match = QueueItems.FirstOrDefault(i => i.Display.Contains(e.Item.Text, StringComparison.Ordinal));
					if (match != null)
					{
						_ = QueueItems.Remove(match);
					}

					ProcessingItemViewModel completed = BuildDisplay(e.Item);
					ProcessedItems.Insert(0, completed);
					if (ProcessedItems.Count > 200)
					{
						ProcessedItems.RemoveAt(ProcessedItems.Count - 1);
					}
				});
			};
		}

		private static ProcessingItemViewModel BuildDisplay(TtsQueueItem item)
		{
			string display = $"{item.VoiceAliasName} :: {item.Username} :: {item.Text}";
			return new ProcessingItemViewModel { Display = display };
		}
	}
}
