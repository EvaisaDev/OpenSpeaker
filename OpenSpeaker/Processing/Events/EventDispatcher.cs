using OpenSpeaker.Infrastructure.Logging;
using OpenSpeaker.Models;
using OpenSpeaker.Integrations.Twitch;
namespace OpenSpeaker.Processing.Events
{
	internal sealed class EventDispatcher
	{
		private readonly ITwitchService _twitch;
		private readonly IEventProcessor _eventProcessor;
		private readonly IAppLogger? _logger;

		public EventDispatcher(ITwitchService twitch, IEventProcessor eventProcessor, IAppLogger? logger = null)
		{
			_twitch = twitch;
			_eventProcessor = eventProcessor;
			_logger = logger;

			_twitch.Follow += (_, e) => _eventProcessor.ProcessAsync(EventTypes.Follow, VariableBuilder.FromFollow(e)).Forget(_logger, $"event:{EventTypes.Follow}");
			_twitch.Sub += (_, e) => _eventProcessor.ProcessAsync(EventTypes.Sub, VariableBuilder.FromSub(e)).Forget(_logger, $"event:{EventTypes.Sub}");
			_twitch.Resub += (_, e) => _eventProcessor.ProcessAsync(EventTypes.Resub, VariableBuilder.FromResub(e)).Forget(_logger, $"event:{EventTypes.Resub}");
			_twitch.GiftSub += (_, e) => _eventProcessor.ProcessAsync(EventTypes.GiftSub, VariableBuilder.FromGiftSub(e)).Forget(_logger, $"event:{EventTypes.GiftSub}");
			_twitch.GiftBomb += (_, e) => _eventProcessor.ProcessAsync(EventTypes.GiftBomb, VariableBuilder.FromGiftBomb(e)).Forget(_logger, $"event:{EventTypes.GiftBomb}");
			_twitch.Cheer += (_, e) => _eventProcessor.ProcessAsync(EventTypes.Cheer, VariableBuilder.FromCheer(e)).Forget(_logger, $"event:{EventTypes.Cheer}");
			_twitch.Raid += (_, e) => _eventProcessor.ProcessAsync(EventTypes.Raid, VariableBuilder.FromRaid(e)).Forget(_logger, $"event:{EventTypes.Raid}");
			_twitch.ChannelPoint += (_, e) => _eventProcessor.ProcessAsync(EventTypes.ChannelPoint, VariableBuilder.FromChannelPoint(e)).Forget(_logger, $"event:{EventTypes.ChannelPoint}");
			_twitch.HypeTrain += (_, e) => _eventProcessor.ProcessAsync(EventTypes.HypeTrain, VariableBuilder.FromHypeTrain(e)).Forget(_logger, $"event:{EventTypes.HypeTrain}");
			_twitch.Goal += (_, e) => _eventProcessor.ProcessAsync(EventTypes.Goal, VariableBuilder.FromGoal(e)).Forget(_logger, $"event:{EventTypes.Goal}");
		}
	}
}
