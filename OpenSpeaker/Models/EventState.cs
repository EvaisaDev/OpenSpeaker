namespace OpenSpeaker.Models
{
	internal sealed class EventState
	{
		public bool Enabled { get; set; } = true;
		public int MinRaidViewers { get; set; }
		public int MinBits { get; set; }
	}
}
