using LiteDB;
using OpenSpeaker.Models;
namespace OpenSpeaker.Data
{
	internal sealed class WordDictionaryRepository(DatabaseContext db)
	{
		private readonly DatabaseContext _db = db;
		private volatile List<WordDictionaryEntry>? _cache;

		public List<WordDictionaryEntry> GetAll()
		{
			return _cache ??= [.. _db.WordDictionary.FindAll()];
		}

		public void Insert(WordDictionaryEntry e)
		{
			_ = _db.WordDictionary.Insert(e);
			_cache = null;
		}

		public void Upsert(WordDictionaryEntry e)
		{
			_ = _db.WordDictionary.Upsert(e);
			_cache = null;
		}

		public void Delete(ObjectId id)
		{
			_ = _db.WordDictionary.Delete(id);
			_cache = null;
		}

		public void Invalidate()
		{
			_cache = null;
		}
	}
}
