namespace OpenSpeaker.Integrations.Sync
{
	internal sealed record SyncInstanceInfo(string SessionToken, string InstanceId, string InstanceName, string Version, string Host, int Port)
	{
		public string Endpoint => $"{Host}:{Port}";
	}
}
