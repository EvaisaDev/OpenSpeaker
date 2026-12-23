using OpenSpeaker.Data;
using OpenSpeaker.Models;
using OpenSpeaker.Processing.Queue;
namespace OpenSpeaker.Processing.Chat
{
	internal sealed class CustomCommandHandler(
		CustomCommandRepository repo,
		ITtsQueue queue) : IChatCommandHandler
	{
		private readonly CustomCommandRepository _repo = repo;
		private readonly ITtsQueue _queue = queue;

		public Task<bool> HandleAsync(string twitchId, string username, List<string> roles, string rawMessage)
		{
			IEnumerable<CustomCommand> commands = _repo.GetAll().Where(c => c.Enabled);
			foreach (CustomCommand? cmd in commands)
			{
				if (!rawMessage.StartsWith(cmd.Trigger, StringComparison.OrdinalIgnoreCase))
				{
					continue;
				}

				if (!cmd.AllowedRoles.Any(roles.Contains) && !roles.Contains(UserRoles.Broadcaster))
				{
					return Task.FromResult(false);
				}

				string text = rawMessage[cmd.Trigger.Length..].Trim();
				if (string.IsNullOrEmpty(text))
				{
					return Task.FromResult(true);
				}

				_queue.Enqueue(new TtsQueueItem
				{
					Text = text,
					VoiceAliasName = cmd.VoiceAliasName,
					UserId = twitchId
				});

				return Task.FromResult(true);
			}

			return Task.FromResult(false);
		}
	}
}
