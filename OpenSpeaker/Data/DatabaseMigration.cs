using LiteDB;
namespace OpenSpeaker.Data
{
	internal sealed class DatabaseMigration(DatabaseContext db)
	{
		private readonly DatabaseContext _db = db;

		public void Run()
		{
			EventConfigRepository eventRepo = new(_db);
			eventRepo.EnsureAllEventTypes();
			MigrateVoiceGateProfiles();
			MigrateSimultaneousMode();
		}

		private void MigrateSimultaneousMode()
		{
			ILiteCollection<BsonDocument> col = _db.RawCollection("appsettings");
			BsonDocument doc = col.FindOne(Query.All());
			if (doc == null)
			{
				return;
			}

			if (doc["SimultaneousMode"].AsBoolean && doc["QueueMode"].AsString == OpenSpeaker.Models.QueueModes.Sequential)
			{
				doc["QueueMode"] = OpenSpeaker.Models.QueueModes.Simultaneous;
				_ = col.Update(doc);
			}
		}

		private void MigrateVoiceGateProfiles()
		{
			ILiteCollection<BsonDocument> col = _db.RawCollection("voicegateprofiles");
			BsonDocument first = col.FindOne(Query.All());
			if (first != null && first["_id"].Type != BsonType.Guid)
			{
				_db.DropCollection("voicegateprofiles");
			}
		}
	}
}
