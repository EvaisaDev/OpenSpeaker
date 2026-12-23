using System.Globalization;
using OpenSpeaker.Integrations.Twitch.TwitchEventArgs;
namespace OpenSpeaker.Processing.Events
{
	internal static class VariableBuilder
	{
		public static Dictionary<string, string> FromFollow(FollowEventArgs e)
		{
			return new()
			{
				["name"] = e.Username
			};
		}

		public static Dictionary<string, string> FromSub(SubEventArgs e)
		{
			return new()
			{
				["name"] = e.Username,
				["subtier"] = TierName(e.Tier),
				["tier"] = e.Tier
			};
		}

		public static Dictionary<string, string> FromResub(ResubEventArgs e)
		{
			return new()
			{
				["name"] = e.Username,
				["subtier"] = TierName(e.Tier),
				["tier"] = e.Tier,
				["cumulative"] = e.CumulativeMonths.ToString(CultureInfo.CurrentCulture),
				["message"] = e.Message
			};
		}

		public static Dictionary<string, string> FromGiftSub(GiftSubEventArgs e)
		{
			return new()
			{
				["name"] = e.GiverUsername,
				["recipient"] = e.RecipientUsername,
				["subtier"] = TierName(e.Tier),
				["tier"] = e.Tier
			};
		}

		public static Dictionary<string, string> FromGiftBomb(GiftBombEventArgs e)
		{
			return new()
			{
				["name"] = e.GiverUsername,
				["gift"] = e.GiftCount.ToString(CultureInfo.CurrentCulture),
				["subtier"] = TierName(e.Tier),
				["tier"] = e.Tier
			};
		}

		public static Dictionary<string, string> FromCheer(CheerEventArgs e)
		{
			return new()
			{
				["name"] = e.Username,
				["bits"] = e.Bits.ToString(CultureInfo.CurrentCulture),
				["message"] = e.Message
			};
		}

		public static Dictionary<string, string> FromRaid(RaidEventArgs e)
		{
			return new()
			{
				["name"] = e.FromUsername,
				["amount"] = e.ViewerCount.ToString(CultureInfo.CurrentCulture)
			};
		}

		public static Dictionary<string, string> FromChannelPoint(ChannelPointEventArgs e)
		{
			return new()
			{
				["name"] = e.Username,
				["title"] = e.RewardTitle,
				["cost"] = e.RewardCost.ToString(CultureInfo.CurrentCulture),
				["input"] = e.Input
			};
		}

		public static Dictionary<string, string> FromHypeTrain(HypeTrainEventArgs e)
		{
			return new()
			{
				["level"] = e.Level.ToString(CultureInfo.CurrentCulture),
				["progress"] = e.Progress.ToString(CultureInfo.CurrentCulture),
				["percent"] = e.Percent.ToString(CultureInfo.CurrentCulture)
			};
		}

		public static Dictionary<string, string> FromGoal(GoalEventArgs e)
		{
			return new()
			{
				["amount"] = e.CurrentAmount.ToString(CultureInfo.CurrentCulture),
				["target"] = e.TargetAmount.ToString(CultureInfo.CurrentCulture)
			};
		}

		public static Dictionary<string, string> FromChat(string username, string displayName, string message)
		{
			return new()
			{
				["name"] = username,
				["displayname"] = displayName,
				["message"] = message
			};
		}

		private static string TierName(string tier)
		{
			return tier switch
			{
				"1000" => "Tier 1",
				"2000" => "Tier 2",
				"3000" => "Tier 3",
				_ => tier
			};
		}
	}
}
