using LiteDB;
using OpenSpeaker.Models;
namespace OpenSpeaker.Data
{
	internal sealed class VoiceSwitchRepository(DatabaseContext db)
	{
		private readonly DatabaseContext _db = db;
		private volatile List<VoiceSwitch>? _cache;

		public List<VoiceSwitch> GetAll()
		{
			return _cache ??= [.. _db.VoiceSwitches.FindAll()];
		}

		public void Insert(VoiceSwitch s)
		{
			_ = _db.VoiceSwitches.Insert(s);
			_cache = null;
		}

		public void Upsert(VoiceSwitch s)
		{
			_ = _db.VoiceSwitches.Upsert(s);
			_cache = null;
		}

		public void Delete(ObjectId id)
		{
			_ = _db.VoiceSwitches.Delete(id);
			_cache = null;
		}

		public void Invalidate()
		{
			_cache = null;
		}
	}
}
