using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class AliasParamRow : BaseViewModel
	{
		public EngineParameterDef Def { get; init; } = null!;

		private string _value = string.Empty;
		public string Value
		{
			get => _value;
			set
			{
				_ = SetField(ref _value, value);
				OnPropertyChanged(nameof(SliderValue));
				OnPropertyChanged(nameof(DisplayValue));
			}
		}

		public bool IsSlider => Def.Type == EngineParameterType.Slider;
		public bool IsComboBox => Def.Type == EngineParameterType.ComboBox;
		public bool IsSearchableVoice => Def.Type == EngineParameterType.SearchableVoice;

		public double SliderValue
		{
			get => double.TryParse(_value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0;
			set => Value = value.ToString("G4", CultureInfo.InvariantCulture);
		}

		public string DisplayValue => !double.TryParse(_value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
					? _value
					: Def.Step >= 1 ? v.ToString("0", CultureInfo.CurrentCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);

		private const int SearchLimit = 100;

		private IVoiceSearchEngine? _search;
		public ObservableCollection<VoiceInfo> VoiceOptions { get; } = [];

		private string _searchText = string.Empty;
		public string SearchText
		{
			get => _searchText;
			set
			{
				if (!SetField(ref _searchText, value))
				{
					return;
				}

				_ = RunSearchAsync(value);
			}
		}

		private VoiceInfo? _selectedVoiceOption;
		public VoiceInfo? SelectedVoiceOption
		{
			get => _selectedVoiceOption;
			set
			{
				_ = SetField(ref _selectedVoiceOption, value);
				if (value != null)
				{
					Value = value.Id;
				}
			}
		}

		public void AttachSearch(IVoiceSearchEngine search)
		{
			_search = search;
			_ = InitAsync();
		}

		private async Task InitAsync()
		{
			if (_search == null)
			{
				return;
			}

			IReadOnlyList<VoiceInfo> top = await _search.TopVoicesAsync(SearchLimit).ConfigureAwait(true);
			SetOptions(top);

			if (!string.IsNullOrEmpty(_value))
			{
				VoiceInfo? current = await _search.ResolveVoiceAsync(_value).ConfigureAwait(true);
				if (current != null)
				{
					if (VoiceOptions.All(v => v.Id != current.Id))
					{
						VoiceOptions.Insert(0, current);
					}

					_ = SetField(ref _selectedVoiceOption, VoiceOptions.First(v => v.Id == current.Id), nameof(SelectedVoiceOption));
				}
			}
		}

		private CancellationTokenSource? _searchCts;
		[SuppressMessage("Performance", "CA1849", Justification = "Synchronous cancellation keeps the token swap atomic on the UI thread.")]
		private async Task RunSearchAsync(string query)
		{
			if (_search == null)
			{
				return;
			}

			_searchCts?.Cancel();
			CancellationTokenSource cts = new();
			_searchCts = cts;
			try
			{
				await Task.Delay(300, cts.Token).ConfigureAwait(true);
				IReadOnlyList<VoiceInfo> results = await _search.SearchVoicesAsync(query, SearchLimit).ConfigureAwait(true);
				if (!cts.IsCancellationRequested)
				{
					SetOptions(results);
				}
			}
			catch (TaskCanceledException) { }
		}

		private void SetOptions(IReadOnlyList<VoiceInfo> voices)
		{
			VoiceOptions.Clear();
			foreach (VoiceInfo v in voices)
			{
				VoiceOptions.Add(v);
			}
		}
	}
}
