namespace OpenSpeaker.Models
{
	internal sealed class ExtensionData
	{
		public int Id { get; set; }
		public string ExtensionId { get; set; } = string.Empty;
		public string Key { get; set; } = string.Empty;
		public string Value { get; set; } = string.Empty;
	}
}
