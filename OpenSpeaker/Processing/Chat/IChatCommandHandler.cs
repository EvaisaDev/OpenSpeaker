namespace OpenSpeaker.Processing.Chat
{
	internal interface IChatCommandHandler
	{
		Task<bool> HandleAsync(string twitchId, string username, List<string> roles, string rawMessage);
	}
}
