namespace OpenSpeaker.Models
{
	internal sealed class WebSocketServerSettings
	{
		public bool AutoStart { get; set; }
		public string Address { get; set; } = "127.0.0.1";
		public int Port { get; set; } = 7580;
		public string Endpoint { get; set; } = "/";
	}
}
