using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using OpenSpeaker.Speech.Audio;
using OpenSpeaker.Data;
using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using OpenSpeaker.Services;
using OpenSpeaker.Speech.TTS;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed record VoiceItem(string DisplayName, string EngineId, string VoiceId)
	{
		public override string ToString()
		{
			return DisplayName;
		}
	}

	[SuppressMessage("Design", "CA1001", Justification = "Lives for the whole application lifetime.")]
	internal sealed class GenericSpeakerViewModel : BaseViewModel
	{
		private readonly TtsEngineRegistry _engineRegistry;
		private readonly VoicePool _voicePool;
		private readonly NAudioPlayer _player;
		private readonly IAppLogger? _logger;

		private List<VoiceItem> _allVoices = [];
		private ObservableCollection<VoiceItem> _voices = [];
		public ObservableCollection<VoiceItem> Voices { get => _voices; private set { _voices = value; OnPropertyChanged(); } }
		public ObservableCollection<AliasParamRow> ParamRows { get; } = [];
		public ObservableCollection<string> SpokenPreviews { get; } = [];
		public event EventHandler? VoicesLoaded;

		private string _voiceFilter = "";
		public string VoiceFilter
		{
			get => _voiceFilter;
			set
			{
				_ = SetField(ref _voiceFilter, value);
				Voices = new ObservableCollection<VoiceItem>(
					string.IsNullOrEmpty(value) ? _allVoices
					: _allVoices.Where(v => v.DisplayName.Contains(value, StringComparison.OrdinalIgnoreCase)));
			}
		}

		private VoiceItem? _selectedVoice;
		public VoiceItem? SelectedVoice
		{
			get => _selectedVoice;
			set
			{
				_ = SetField(ref _selectedVoice, value);
				if (value != null && !string.IsNullOrEmpty(_voiceFilter))
				{
					VoiceFilter = "";
				}

				RebuildParamRows();
			}
		}

		private int _volume = 100;
		public int Volume { get => _volume; set => SetField(ref _volume, value); }

		private string _text = "This is a test message";
		public string Text { get => _text; set => SetField(ref _text, value); }

		private string _status = "Loading voices...";
		public string Status { get => _status; set => SetField(ref _status, value); }

		public AsyncRelayCommand SpeakCommand { get; }
		public RelayCommand ResetVolumeCommand { get; }

		public RelayCommand SaveCommand { get; }

		private readonly SettingsRepository _settingsRepo;
		private AudioData? _lastAudio;

		public bool CanSave => _lastAudio is { IsEmpty: false };

		public GenericSpeakerViewModel(TtsEngineRegistry engineRegistry, VoicePool voicePool, SettingsRepository settingsRepo, IAppLogger? logger = null)
		{
			_engineRegistry = engineRegistry;
			_voicePool = voicePool;
			_settingsRepo = settingsRepo;
			_player = new NAudioPlayer();
			_logger = logger;

			SaveCommand = new RelayCommand(SaveAudio, () => CanSave);
			SpeakCommand = new AsyncRelayCommand(SpeakAsync);
			ResetVolumeCommand = new RelayCommand(() => Volume = 100);

			_ = LoadVoicesAsync();
		}

		private async Task LoadVoicesAsync()
		{
			IReadOnlyList<(string EngineId, VoiceInfo Voice)> all = await _voicePool.GetAllAsync().ConfigureAwait(true);
			Application.Current?.Dispatcher.Invoke(() =>
			{
				_allVoices = [.. all.Select(((string engineId, VoiceInfo voice) x) =>
				{
					string locale = x.voice.Locale ?? string.Empty;
					string name = x.voice.Name;
					if (!string.IsNullOrEmpty(locale) && !name.Contains(locale, StringComparison.OrdinalIgnoreCase))
					{
						name = $"{name} ({locale})";
					}

					return new VoiceItem($"{_engineRegistry.GetDisplayName(x.engineId)}: {name}", x.engineId, x.voice.Id);
				})];
				Voices = new ObservableCollection<VoiceItem>(_allVoices);
				SelectedVoice = Voices.FirstOrDefault();
				Status = Voices.Count > 0 ? "Waiting..." : "No voices loaded.";
				VoicesLoaded?.Invoke(this, EventArgs.Empty);
			});
		}

		private void RebuildParamRows()
		{
			ParamRows.Clear();
			if (_selectedVoice == null)
			{
				return;
			}

			ITtsEngine? engine = _engineRegistry.GetEngine(_selectedVoice.EngineId);
			foreach (EngineParameterDef def in engine?.GetParameters() ?? [])
			{
				AliasParamRow row = new() { Def = def, Value = def.Default };
				if (def.Type == EngineParameterType.SearchableVoice && engine is IVoiceSearchEngine search)
				{
					row.AttachSearch(search);
				}

				ParamRows.Add(row);
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private void SaveAudio()
		{
			if (_lastAudio == null || _lastAudio.IsEmpty)
			{
				return;
			}

			Microsoft.Win32.SaveFileDialog dialog = new()
			{
				Filter = "WAV audio (*.wav)|*.wav",
				DefaultExt = ".wav",
				FileName = $"speech_{DateTime.Now:yyyyMMdd_HHmmss}.wav"
			};
			if (dialog.ShowDialog() != true)
			{
				return;
			}

			try
			{
				WavFileSaver.SaveTo(_lastAudio, dialog.FileName);
				Status = $"Saved to {dialog.FileName}";
			}
			catch (Exception ex)
			{
				_logger?.Error($"Generic speaker save error: {ex.Message}");
				Status = $"Error: {ex.Message}";
			}
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task SpeakAsync()
		{
			if (string.IsNullOrWhiteSpace(Text) || SelectedVoice == null)
			{
				return;
			}

			Status = "Speaking...";
			try
			{
				ITtsEngine engine = _engineRegistry.GetEngine(SelectedVoice.EngineId) ?? _engineRegistry.GetDefaultEngine();
				Dictionary<string, string> paramDict = ParamRows.ToDictionary(r => r.Def.Key, r => r.Value);
				AudioData audio = await engine.SynthesizeAsync(Text, SelectedVoice.VoiceId, new SynthParams(paramDict)).ConfigureAwait(true);

				if (!audio.IsEmpty)
				{
					_lastAudio = audio;

					AppSettings settings = _settingsRepo.GetSettings();
					if (settings.SaveTts && !string.IsNullOrEmpty(settings.SaveTtsFolder))
					{
						List<string> paramValues = [.. engine.GetParameters().Select(p => paramDict.TryGetValue(p.Key, out string? v) ? v : p.Default)];
						_ = WavFileSaver.Save(audio, settings.SaveTtsFolder, paramValues, null, null);
					}

					await _player.PlayAsync(audio, string.Empty, Volume).ConfigureAwait(true);
					Application.Current?.Dispatcher.Invoke(() =>
					{
						SpokenPreviews.Insert(0, $"[{SelectedVoice.DisplayName}] {Text}");
						if (SpokenPreviews.Count > 100)
						{
							SpokenPreviews.RemoveAt(SpokenPreviews.Count - 1);
						}
					});
				}

				Status = "Done.";
			}
			catch (Exception ex)
			{
				_logger?.Error($"Generic speaker error: {ex.Message}");
				Status = $"Error: {ex.Message}";
			}
		}
	}
}
