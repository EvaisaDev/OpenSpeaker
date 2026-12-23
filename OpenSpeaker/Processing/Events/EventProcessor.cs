using OpenSpeaker.Data;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
using OpenSpeaker.Processing.Text;
namespace OpenSpeaker.Processing.Events
{
	internal sealed class EventProcessor(
		EventConfigRepository eventConfigRepo,
		ITtsQueue queue,
		SettingsRepository settingsRepo) : IEventProcessor
	{
		private readonly EventConfigRepository _eventConfigRepo = eventConfigRepo;
		private readonly ITtsQueue _queue = queue;
		private readonly SettingsRepository _settingsRepo = settingsRepo;

		public async Task ProcessAsync(string eventType, Dictionary<string, string> variables, string? aliasOverride = null)
		{
			await Task.Run(() =>
			{
				AppSettings settings = _settingsRepo.GetSettings();
				if (!settings.Enabled || !settings.EventsEnabled)
				{
					return;
				}

				EventConfig? config = _eventConfigRepo.GetByEventType(eventType);
				if (config == null || !config.Enabled || !config.State.Enabled)
				{
					return;
				}

				if (!CheckThreshold(eventType, config.State, variables))
				{
					return;
				}

				EventMessage? message = WeightedMessagePicker.Pick(config.Messages);
				if (message == null)
				{
					return;
				}

				string text = VariableSubstitutor.Substitute(message.Template, variables);
				if (string.IsNullOrWhiteSpace(text))
				{
					return;
				}

				string alias = aliasOverride ?? config.VoiceAliasOverride;
				if (string.IsNullOrEmpty(alias))
				{
					alias = settings.GlobalEventVoiceAlias;
				}

				if (string.IsNullOrEmpty(alias))
				{
					alias = settings.DefaultVoiceAlias;
				}

				_queue.Enqueue(new TtsQueueItem
				{
					Text = text,
					VoiceAliasName = alias,
					SourceEvent = eventType
				});
			}).ConfigureAwait(true);
		}

		private static bool CheckThreshold(string type, EventState state, Dictionary<string, string> vars)
		{
			if (type == EventTypes.Raid && state.MinRaidViewers > 0)
			{
				if (vars.TryGetValue("amount", out string? v) && int.TryParse(v, out int viewers))
				{
					return viewers >= state.MinRaidViewers;
				}
			}

			if (type == EventTypes.Cheer && state.MinBits > 0)
			{
				if (vars.TryGetValue("bits", out string? v) && int.TryParse(v, out int bits))
				{
					return bits >= state.MinBits;
				}
			}

			return true;
		}
	}
}
