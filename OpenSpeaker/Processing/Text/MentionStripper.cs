namespace OpenSpeaker.Processing.Text
{
	internal static class MentionStripper
	{
		public static string StripLeadingMention(string message)
		{
			if (string.IsNullOrEmpty(message) || message[0] != '@')
			{
				return message;
			}

			int space = message.IndexOf(' ', StringComparison.Ordinal);
			return space < 0 ? string.Empty : message[(space + 1)..].TrimStart();
		}
	}
}
