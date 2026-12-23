using System.Diagnostics.CodeAnalysis;
namespace OpenSpeaker.Models
{
	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by LiteDB deserialization.")]
	internal sealed class ExtensionConfig
	{
		public int Id { get; set; }
		public string ExtensionId { get; set; } = string.Empty;
		public Dictionary<string, string> AuthValues { get; set; } = [];
	}
}
