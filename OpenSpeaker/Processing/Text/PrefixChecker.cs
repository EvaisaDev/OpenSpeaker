namespace OpenSpeaker.Processing.Text
{
	internal static class PrefixChecker
	{
		public static bool StartsWithIgnoredPrefix(string message, IEnumerable<string> ignoredPrefixes)
		{
			foreach (string prefix in ignoredPrefixes)
			{
				if (!string.IsNullOrEmpty(prefix) && message.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
				{
					return true;
				}
			}
			return false;
		}
	}
}
