using LiteDB;
namespace OpenSpeaker.Models
{
	internal sealed class UserRecord
	{
		[BsonId]
		public ObjectId Id { get; set; } = ObjectId.NewObjectId();
		public string TwitchId { get; set; } = string.Empty;
		public string Username { get; set; } = string.Empty;
		public string Nickname { get; set; } = string.Empty;
		public string AliasName { get; set; } = string.Empty;
		public string StickyVoiceId { get; set; } = string.Empty;
		public string StickyVoiceEngineId { get; set; } = string.Empty;
		public bool IsIgnored { get; set; }
		public bool IsForced { get; set; }
		public bool IsRegular { get; set; }
		public bool IsSubscribed { get; set; }
		public DateTime LastActive { get; set; } = DateTime.MinValue;
		public string Role { get; set; } = "Viewer";
		public List<PastVoiceEntry> PastVoices { get; set; } = [];
		public override string ToString()
		{
			return Username;
		}
	}

	internal sealed class PastVoiceEntry
	{
		public string VoiceId { get; set; } = string.Empty;
		public string EngineId { get; set; } = string.Empty;
		public DateTime LastUsed { get; set; }
	}
}
