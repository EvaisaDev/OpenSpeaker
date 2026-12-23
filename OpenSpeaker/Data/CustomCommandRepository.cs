using LiteDB;
using OpenSpeaker.Models;
namespace OpenSpeaker.Data
{
	internal sealed class CustomCommandRepository(DatabaseContext db)
	{
		private readonly DatabaseContext _db = db;
		private volatile List<CustomCommand>? _cache;

		public List<CustomCommand> GetAll()
		{
			return _cache ??= [.. _db.CustomCommands.FindAll().OrderBy(c => c.Trigger)];
		}

		public void Upsert(CustomCommand cmd)
		{
			_ = _db.CustomCommands.Upsert(cmd);
			_cache = null;
		}

		public void Delete(ObjectId id)
		{
			_ = _db.CustomCommands.Delete(id);
			_cache = null;
		}

		public void Invalidate()
		{
			_cache = null;
		}
	}
}
