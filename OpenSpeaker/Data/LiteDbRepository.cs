using LiteDB;
namespace OpenSpeaker.Data
{
	internal class LiteDbRepository<T>(ILiteCollection<T> collection) : IRepository<T>
	{
		protected readonly ILiteCollection<T> _collection = collection;

		public T? Get(object id)
		{
			return _collection.FindById(new BsonValue(id));
		}

		public IEnumerable<T> GetAll()
		{
			return _collection.FindAll();
		}

		public void Upsert(T entity)
		{
			_ = _collection.Upsert(entity);
		}

		public bool Delete(object id)
		{
			return _collection.Delete(new BsonValue(id));
		}
	}
}
