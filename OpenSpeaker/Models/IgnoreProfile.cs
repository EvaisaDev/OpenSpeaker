using LiteDB;
namespace OpenSpeaker.Models
{
	internal sealed class IgnoreProfile
	{
		[BsonId]
		public ObjectId Id { get; set; } = ObjectId.NewObjectId();
		public string Name { get; set; } = string.Empty;
		public List<string> ExcludedVoiceIds { get; set; } = [];
		public List<string> ExcludedLocales { get; set; } = [];
		public bool IsActive { get; set; }
	}
}
