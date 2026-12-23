using LiteDB;
namespace OpenSpeaker.Models
{
	internal sealed class ChannelReward
	{
		[BsonId]
		public ObjectId Id { get; set; } = ObjectId.NewObjectId();
		public string TwitchRewardId { get; set; } = string.Empty;
		public string Title { get; set; } = string.Empty;
		public int Cost { get; set; }
		public bool IsIgnored { get; set; }
		public bool SayInput { get; set; }
		public string VoiceAliasName { get; set; } = string.Empty;
		public List<EventMessage> Messages { get; set; } = [];
	}
}
