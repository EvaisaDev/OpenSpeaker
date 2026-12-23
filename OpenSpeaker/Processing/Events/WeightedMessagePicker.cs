using System.Security.Cryptography;
using OpenSpeaker.Models;
namespace OpenSpeaker.Processing.Events
{
	internal static class WeightedMessagePicker
	{
		public static EventMessage? Pick(IEnumerable<EventMessage> messages)
		{
			List<EventMessage> enabled = [.. messages.Where(m => m.Enabled && m.Weight > 0)];
			if (enabled.Count == 0)
			{
				return null;
			}

			int totalWeight = enabled.Sum(m => m.Weight);
			int roll = RandomNumberGenerator.GetInt32(0, totalWeight);

			int cumulative = 0;
			foreach (EventMessage msg in enabled)
			{
				cumulative += msg.Weight;
				if (roll < cumulative)
				{
					return msg;
				}
			}

			return enabled.Last();
		}
	}
}
