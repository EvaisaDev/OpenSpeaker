namespace OpenSpeaker.Processing.Events
{
	internal interface IEventProcessor
	{
		Task ProcessAsync(string eventType, Dictionary<string, string> variables, string? aliasOverride = null);
	}
}
