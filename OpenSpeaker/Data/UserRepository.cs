using System.Diagnostics.CodeAnalysis;
using OpenSpeaker.Models;
namespace OpenSpeaker.Data
{
	internal sealed class UserRepository(DatabaseContext db) : LiteDbRepository<UserRecord>(db.Users)
	{
		public UserRecord? FindByTwitchId(string twitchId)
		{
			return _collection.FindOne(u => u.TwitchId == twitchId);
		}

		[SuppressMessage("Globalization", "CA1304", Justification = "LiteDB translates this expression to LOWER().")]
		[SuppressMessage("Globalization", "CA1311", Justification = "LiteDB translates this expression to LOWER().")]
		[SuppressMessage("Performance", "CA1862", Justification = "LiteDB translates this expression to LOWER().")]
		[SuppressMessage("Globalization", "CA1308", Justification = "Usernames are stored and indexed in lowercase.")]
		public UserRecord? FindByUsername(string username)
		{
			string name = username.TrimStart('@').ToLowerInvariant();
			return _collection.FindOne(u => u.Username.ToLower() == name);
		}

		public List<UserRecord> GetIgnored()
		{
			return [.. _collection.Find(u => u.IsIgnored)];
		}
	}
}
