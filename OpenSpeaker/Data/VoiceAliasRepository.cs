using OpenSpeaker.Models;
namespace OpenSpeaker.Data
{
	internal sealed class VoiceAliasRepository(DatabaseContext db) : LiteDbRepository<VoiceAlias>(db.VoiceAliases)
	{
		public VoiceAlias? GetByName(string name)
		{
			return _collection.FindOne(a => a.Name == name);
		}

		public IEnumerable<VoiceAlias> GetAllSorted()
		{
			return _collection.FindAll().OrderBy(a => a.Name);
		}

		public const string DefaultAliasName = "Default";

		public void EnsureDefaultAlias(string defaultVoiceId)
		{
			if (GetByName(DefaultAliasName) != null)
			{
				return;
			}

			Upsert(new VoiceAlias
			{
				Name = DefaultAliasName,
				EngineId = EngineIds.Sapi5,
				VoiceId = defaultVoiceId,
				VoiceIds = string.IsNullOrEmpty(defaultVoiceId)
					? []
					: [defaultVoiceId],
			});
		}
	}
}
