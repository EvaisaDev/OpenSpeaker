using LiteDB;
using OpenSpeaker.Models;
namespace OpenSpeaker.Data
{
	internal sealed class RegexReplacementRepository(DatabaseContext db)
	{
		private readonly DatabaseContext _db = db;
		private volatile List<RegexReplacement>? _cache;

		public List<RegexReplacement> GetAll()
		{
			return _cache ??= [.. _db.RegexReplacements.FindAll()];
		}

		public int Count()
		{
			return _db.RegexReplacements.Count();
		}

		public void Insert(RegexReplacement r)
		{
			_ = _db.RegexReplacements.Insert(r);
			_cache = null;
		}

		public void Upsert(RegexReplacement r)
		{
			_ = _db.RegexReplacements.Upsert(r);
			_cache = null;
		}

		public void Delete(ObjectId id)
		{
			_ = _db.RegexReplacements.Delete(id);
			_cache = null;
		}

		public void Invalidate()
		{
			_cache = null;
		}
	}
}
