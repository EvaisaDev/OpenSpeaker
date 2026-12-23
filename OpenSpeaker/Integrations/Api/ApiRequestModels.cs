using System.Diagnostics.CodeAnalysis;
using Newtonsoft.Json;
namespace OpenSpeaker.Integrations.Api
{
	internal class BaseRequest
	{
		[JsonProperty("id")]
		public string Id { get; set; } = string.Empty;

		[JsonProperty("request")]
		public string Request { get; set; } = string.Empty;

		[JsonIgnore]
		public Newtonsoft.Json.Linq.JObject? Raw { get; set; }
	}

	internal sealed class SpeakRequest : BaseRequest
	{
		[JsonProperty("voice")]
		public string Voice { get; set; } = string.Empty;

		[JsonProperty("message")]
		public string Message { get; set; } = string.Empty;

		[JsonProperty("badWordFilter")]
		public bool BadWordFilter { get; set; } = true;

		[JsonProperty("silent")]
		public bool Silent { get; set; } = false;

		[JsonProperty("delay")]
		public bool Delay { get; set; } = false;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class ModeRequest : BaseRequest
	{
		[JsonProperty("mode")]
		public string Mode { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class EventsRequest : BaseRequest
	{
		[JsonProperty("state")]
		public string State { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class SubscribeRequest : BaseRequest
	{
		[JsonProperty("events")]
		public Newtonsoft.Json.Linq.JToken? Events { get; set; }
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class VoiceGateProfileRequest : BaseRequest
	{
		[JsonProperty("profile")]
		public VoiceGateProfileId? Profile { get; set; }
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class VoiceGateProfileId
	{
		[JsonProperty("id")]
		public string Id { get; set; } = string.Empty;
	}

	internal class UdpBaseRequest
	{
		[JsonProperty("command")]
		public string Command { get; set; } = string.Empty;

		[JsonProperty("id")]
		public string Id { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class UdpSpeakRequest : UdpBaseRequest
	{
		[JsonProperty("voice")]
		public string Voice { get; set; } = string.Empty;

		[JsonProperty("message")]
		public string Message { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class UdpEventsRequest : UdpBaseRequest
	{
		[JsonProperty("state")]
		public string State { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class UdpRegRequest : UdpBaseRequest
	{
		[JsonProperty("mode")]
		public string Mode { get; set; } = string.Empty;

		[JsonProperty("user")]
		public string User { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class UdpSetRequest : UdpBaseRequest
	{
		[JsonProperty("method")]
		public string Method { get; set; } = string.Empty;

		[JsonProperty("username")]
		public string Username { get; set; } = string.Empty;

		[JsonProperty("nickname")]
		public string Nickname { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class UdpAssignRequest : UdpBaseRequest
	{
		[JsonProperty("method")]
		public string Method { get; set; } = string.Empty;

		[JsonProperty("username")]
		public string Username { get; set; } = string.Empty;
	}

	[SuppressMessage("Performance", "CA1812", Justification = "Instantiated by JSON deserialization.")]
	internal sealed class UdpProfileRequest : UdpBaseRequest
	{
		[JsonProperty("profile")]
		public string Profile { get; set; } = string.Empty;
	}
}
