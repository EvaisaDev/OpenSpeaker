using OpenSpeaker.Models;
namespace OpenSpeaker.Services.Users
{
	internal static class PermissionChecker
	{
		public static bool CanSpeak(UserRecord user, List<string> roles, AppSettings settings)
		{
			return !user.IsIgnored && (user.IsForced || roles.Contains(UserRoles.Broadcaster) || (roles.Contains(UserRoles.Moderator) && settings.AllowModerators) || ((roles.Contains(UserRoles.Subscriber) || user.IsSubscribed) && settings.AllowSubscribers) || (roles.Contains(UserRoles.VIP) && settings.AllowVIPs) || (user.IsRegular && settings.AllowRegulars) || settings.AllowEveryone);
		}

		public static List<string> DetermineRoles(bool isBroadcaster, bool isModerator, bool isSubscriber, bool isVip)
		{
			List<string> roles = [UserRoles.Everyone];
			if (isBroadcaster)
			{
				roles.Add(UserRoles.Broadcaster);
			}

			if (isModerator)
			{
				roles.Add(UserRoles.Moderator);
			}

			if (isSubscriber)
			{
				roles.Add(UserRoles.Subscriber);
			}

			if (isVip)
			{
				roles.Add(UserRoles.VIP);
			}

			return roles;
		}
	}
}
