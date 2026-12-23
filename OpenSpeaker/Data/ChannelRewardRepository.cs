using LiteDB;
using OpenSpeaker.Models;
namespace OpenSpeaker.Data
{
	internal sealed class ChannelRewardRepository(DatabaseContext db)
	{
		private readonly DatabaseContext _db = db;

		public List<ChannelReward> GetAll()
		{
			return [.. _db.ChannelRewards.FindAll().OrderBy(r => r.Title)];
		}

		public ChannelReward? GetByTwitchId(string twitchId)
		{
			return _db.ChannelRewards.FindOne(r => r.TwitchRewardId == twitchId);
		}

		public void Upsert(ChannelReward reward)
		{
			_ = _db.ChannelRewards.Upsert(reward);
		}

		public void Delete(ObjectId id)
		{
			_ = _db.ChannelRewards.Delete(id);
		}

		public void UpsertMany(IEnumerable<ChannelReward> rewards)
		{
			foreach (ChannelReward r in rewards)
			{
				_ = _db.ChannelRewards.Upsert(r);
			}
		}
	}
}
