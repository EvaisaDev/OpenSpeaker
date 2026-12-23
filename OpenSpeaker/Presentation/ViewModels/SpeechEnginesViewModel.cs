using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Windows;
using OpenSpeaker.Data;
using OpenSpeaker.Integrations.Extensions;
using OpenSpeaker.Models;
using OpenSpeaker.Services;
using OpenSpeaker.Speech.TTS;
using OpenSpeaker.Presentation.Views;
using OpenSpeaker.Presentation.Dialogs;
namespace OpenSpeaker.Presentation.ViewModels
{
	internal sealed class SpeechEngineItem : BaseViewModel
	{
		public string EngineId { get; init; } = string.Empty;
		public string DisplayName { get; init; } = string.Empty;
		public ObservableCollection<string> Voices { get; } = [];
		public Dictionary<string, VoiceInfo> VoiceById { get; } = [];
		public string VoiceCount => $"{DisplayName} Voices ({Voices.Count})";
		public void RefreshVoiceCount()
		{
			OnPropertyChanged(nameof(VoiceCount));
		}
	}

	internal sealed class AliasUsageItem : BaseViewModel
	{
		public VoiceAlias Alias { get; init; } = null!;
		public string Name { get; init; } = string.Empty;

		private string _voiceLabel = string.Empty;
		public string VoiceLabel { get => _voiceLabel; set => SetField(ref _voiceLabel, value); }
	}

	internal sealed class SpeechEnginesViewModel : BaseViewModel
	{
		private readonly DatabaseContext _db;
		private readonly TtsEngineRegistry _registry;
		private readonly VoicePool _voicePool;
		private readonly ExtensionManager _extensions;
		private readonly VoiceAliasRepository _aliasRepo;
		private readonly IDialogService _dialogs;

		public ObservableCollection<SpeechEngineItem> Engines { get; } = [];

		private SpeechEngineItem? _selectedEngine;
		public SpeechEngineItem? SelectedEngine
		{
			get => _selectedEngine;
			set
			{
				_ = SetField(ref _selectedEngine, value);
				if (value != null)
				{
					_ = LoadVoicesAsync(value);
					_aliasSearchFilter = string.Empty;
					OnPropertyChanged(nameof(AliasSearchFilter));
					RefreshEngineAliases(value);
				}
			}
		}

		public ObservableCollection<AliasUsageItem> EngineAliases { get; } = [];
		private List<AliasUsageItem> _allEngineAliases = [];

		private string _aliasSearchFilter = string.Empty;
		public string AliasSearchFilter
		{
			get => _aliasSearchFilter;
			set { _ = SetField(ref _aliasSearchFilter, value); ApplyAliasSearchFilter(); }
		}

		public AsyncRelayCommand ShowAddDialogCommand { get; }
		public RelayCommand RemoveCommand { get; }
		public RelayCommand ReloadCommand { get; }

		public SpeechEnginesViewModel(DatabaseContext db, TtsEngineRegistry registry, VoicePool voicePool, ExtensionManager extensions, VoiceAliasRepository aliasRepo, IDialogService? dialogs = null)
		{
			_db = db;
			_registry = registry;
			_voicePool = voicePool;
			_extensions = extensions;
			_aliasRepo = aliasRepo;
			_dialogs = dialogs ?? new DialogService();

			ShowAddDialogCommand = new AsyncRelayCommand(ShowAddDialog);
			RemoveCommand = new RelayCommand(RemoveEngine, () => SelectedEngine != null);
			ReloadCommand = new RelayCommand(ReloadEngines);

			Refresh();
		}

		public void Refresh()
		{
			Engines.Clear();
			List<EngineConfig> enabled = [.. _db.EngineConfigs.FindAll().Where(c => c.Enabled)];

			SpeechEngineItem sapi5 = new() { EngineId = EngineIds.Sapi5, DisplayName = EngineConfigViewModel.GetDisplayName(EngineIds.Sapi5) };
			Engines.Add(sapi5);
			_ = LoadVoicesAsync(sapi5);

			foreach (EngineConfig? cfg in enabled.Where(c => c.EngineId != EngineIds.Sapi5))
			{
				string displayName = cfg.EngineId.StartsWith("ext:", StringComparison.Ordinal)
					? _extensions.GetDisplayName(cfg.EngineId)
					: EngineConfigViewModel.GetDisplayName(cfg.EngineId);

				SpeechEngineItem item = new() { EngineId = cfg.EngineId, DisplayName = displayName };
				Engines.Add(item);
				_ = LoadVoicesAsync(item);
			}

			foreach (CustomApiDefinition? api in _db.CustomApis.FindAll().Where(a => a.Enabled))
			{
				SpeechEngineItem item = new() { EngineId = api.EngineId, DisplayName = api.Name };
				Engines.Add(item);
				_ = LoadVoicesAsync(item);
			}

			SelectedEngine = Engines.FirstOrDefault();
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task LoadVoicesAsync(SpeechEngineItem item)
		{
			ITtsEngine? engine = _registry.GetEngine(item.EngineId);
			if (engine == null)
			{
				return;
			}

			IReadOnlyList<VoiceInfo> voices;
			try
			{
				voices = await engine.GetVoicesAsync().ConfigureAwait(false);
			}
			catch
			{
				if (item.EngineId != EngineIds.Sapi5 && !item.EngineId.StartsWith("ext:", StringComparison.Ordinal))
				{
					MarkEngineFailed(item);
				}

				return;
			}

			if (voices.Count == 0 && item.EngineId != EngineIds.Sapi5 && !item.EngineId.StartsWith("ext:", StringComparison.Ordinal))
			{
				MarkEngineFailed(item);
				return;
			}

			_ = (Application.Current?.Dispatcher.BeginInvoke(() =>
			{
				item.Voices.Clear();
				item.VoiceById.Clear();
				foreach (VoiceInfo v in voices)
				{
					item.Voices.Add($"{item.DisplayName} - {v.Name}");
					item.VoiceById[v.Id] = v;
				}
				item.RefreshVoiceCount();
				if (ReferenceEquals(item, SelectedEngine))
				{
					RefreshEngineAliases(item);
				}
			}));
		}

		public void RefreshEngineAliases(SpeechEngineItem item)
		{
			ITtsEngine? engine = _registry.GetEngine(item.EngineId);
			string? voiceParamKey = engine?.GetParameters().FirstOrDefault(p => p.Type == EngineParameterType.SearchableVoice)?.Key;

			List<VoiceAlias> aliases = [.. _aliasRepo.GetAllSorted().Where(a => a.EngineId == item.EngineId)];
			List<AliasUsageItem> usageItems = [.. aliases.Select(a => new AliasUsageItem
			{
				Alias = a,
				Name = a.Name,
				VoiceLabel = ResolveVoiceLabel(a, item, voiceParamKey)
			})];

			_allEngineAliases = usageItems;
			ApplyAliasSearchFilter();

			if (voiceParamKey != null && engine is IVoiceSearchEngine search)
			{
				_ = ResolveSearchableVoiceLabelsAsync(search, voiceParamKey, usageItems);
			}
		}

		private static string ResolveVoiceLabel(VoiceAlias alias, SpeechEngineItem item, string? voiceParamKey)
		{
			if (voiceParamKey != null)
			{
				string voiceParam = SynthParams.FromJson(alias.EngineParamsJson).Str(voiceParamKey, string.Empty);
				return string.IsNullOrEmpty(voiceParam) ? "No voice selected" : "Loading...";
			}
			return string.IsNullOrEmpty(alias.VoiceId)
				? "No voice selected"
				: item.VoiceById.TryGetValue(alias.VoiceId, out VoiceInfo? voice) ? voice.Name : alias.VoiceId;
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static async Task ResolveSearchableVoiceLabelsAsync(IVoiceSearchEngine search, string voiceParamKey, List<AliasUsageItem> items)
		{
			Dictionary<string, string> cache = [];
			foreach (AliasUsageItem item in items)
			{
				string voiceParam = SynthParams.FromJson(item.Alias.EngineParamsJson).Str(voiceParamKey, string.Empty);
				if (string.IsNullOrEmpty(voiceParam))
				{
					continue;
				}

				if (!cache.TryGetValue(voiceParam, out string? label))
				{
					VoiceInfo? resolved;
					try { resolved = await search.ResolveVoiceAsync(voiceParam).ConfigureAwait(true); }
					catch { resolved = null; }
					label = resolved?.Name ?? voiceParam;
					cache[voiceParam] = label;
				}

				AliasUsageItem target = item;
				string resolvedLabel = label;
				_ = (Application.Current?.Dispatcher.BeginInvoke(() => target.VoiceLabel = resolvedLabel));
			}
		}

		private void ApplyAliasSearchFilter()
		{
			IEnumerable<AliasUsageItem> filtered = string.IsNullOrEmpty(_aliasSearchFilter)
				? _allEngineAliases
				: _allEngineAliases.Where(a => a.Name.Contains(_aliasSearchFilter, StringComparison.OrdinalIgnoreCase));
			EngineAliases.Clear();
			foreach (AliasUsageItem? a in filtered)
			{
				EngineAliases.Add(a);
			}
		}

		private void MarkEngineFailed(SpeechEngineItem item)
		{
			EngineConfig cfg = _db.EngineConfigs.FindOne(c => c.EngineId == item.EngineId);
			if (cfg != null)
			{
				cfg.Enabled = false;
				_ = _db.EngineConfigs.Upsert(cfg);
			}
			_voicePool.Invalidate();
			_ = (Application.Current?.Dispatcher.BeginInvoke(() => Engines.Remove(item)));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private async Task ShowAddDialog()
		{
			HashSet<string> alreadyAdded = Engines.Select(e => e.EngineId).ToHashSet(StringComparer.OrdinalIgnoreCase);
			List<EngineOption> options =
			[
				.. TtsEngineFactory.BuiltIn
								.Where(d => d.Id != EngineIds.Sapi5 && !alreadyAdded.Contains(d.Id))
								.Select(d => new EngineOption(d.Id, d.DisplayName))
,
				.. _extensions.SpeechEngines
						.Where(e => !alreadyAdded.Contains(e.EngineId))
						.Select(e => new EngineOption(e.EngineId, e.DisplayName)),
			];

			if (options.Count == 0)
			{
				return;
			}

			EngineConfigViewModel? vm = null;
			Window? dialog = null;
			vm = new EngineConfigViewModel(options, () => dialog?.Close(), _extensions);
			dialog = new EngineConfigWindow(vm) { Owner = Application.Current.MainWindow };
			_ = dialog.ShowDialog();

			if (!vm.Confirmed)
			{
				return;
			}

			string engineId = vm.SelectedEngine!.Id;
			string configJson = vm.BuildConfigJson();

			EngineConfig existing = _db.EngineConfigs.FindOne(c => c.EngineId == engineId);
			if (existing != null)
			{
				existing.Enabled = true;
				existing.ConfigJson = configJson;
				_ = _db.EngineConfigs.Upsert(existing);
			}
			else
			{
				_ = _db.EngineConfigs.Insert(new EngineConfig { EngineId = engineId, Enabled = true, ConfigJson = configJson });
			}

			_registry.Reload();

			ITtsEngine? engine = _registry.GetEngine(engineId);
			if (engine != null)
			{
				IReadOnlyList<VoiceInfo> voices;
				try { voices = await engine.GetVoicesAsync().ConfigureAwait(true); }
				catch (Exception ex)
				{
					RevertEngineConfig(engineId);
					_dialogs.ShowWarning($"Failed to connect: {ex.Message}", "Authentication Failed");
					return;
				}

				if (voices.Count == 0)
				{
					RevertEngineConfig(engineId);
					_dialogs.ShowWarning("The engine returned no voices, check your credentials.", "Authentication Failed");
					return;
				}
			}

			_voicePool.Invalidate();
			Refresh();
		}

		private void RevertEngineConfig(string engineId)
		{
			EngineConfig cfg = _db.EngineConfigs.FindOne(c => c.EngineId == engineId);
			if (cfg == null)
			{
				return;
			}

			cfg.Enabled = false;
			_ = _db.EngineConfigs.Upsert(cfg);
			_registry.Reload();
		}

		private void ReloadEngines()
		{
			_registry.Reload();
			_voicePool.Invalidate();
			Refresh();
		}

		private void RemoveEngine()
		{
			if (_selectedEngine == null || _selectedEngine.EngineId == EngineIds.Sapi5)
			{
				return;
			}

			if (_selectedEngine.EngineId.StartsWith("custom:", StringComparison.CurrentCulture))
			{
				return;
			}

			EngineConfig existing = _db.EngineConfigs.FindOne(c => c.EngineId == _selectedEngine.EngineId);
			if (existing != null)
			{
				existing.Enabled = false;
				_ = _db.EngineConfigs.Upsert(existing);
			}
			_registry.Reload();
			_voicePool.Invalidate();
			Refresh();
		}
	}
}
