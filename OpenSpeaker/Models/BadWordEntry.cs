using System.Diagnostics.CodeAnalysis;
using LiteDB;
namespace OpenSpeaker.Models
{
	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by LiteDB deserialization.")]
	internal sealed class BadWordEntry
	{
		[BsonId]
		public ObjectId Id { get; set; } = ObjectId.NewObjectId();
		public string Word { get; set; } = string.Empty;
	}
}
