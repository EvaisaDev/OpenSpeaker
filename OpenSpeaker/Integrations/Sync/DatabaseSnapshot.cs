using System.Diagnostics.CodeAnalysis;
using System.IO;
using LiteDB;
using OpenSpeaker.Data;
namespace OpenSpeaker.Integrations.Sync
{
	internal static class DatabaseSnapshot
	{
		public const int FormatVersion = 1;

		private static readonly string[] PreservedSettingsFields =
		[
			"InstanceId", "InstanceName", "WindowLeft", "WindowTop", "WindowWidth", "WindowHeight", "LastSeenVersion"
		];

		public static string Export(DatabaseContext db, string appVersion)
		{
			BsonDocument collections = [];
			foreach (string name in db.GetCollectionNames())
			{
				collections[name] = new BsonArray(db.RawCollection(name).FindAll());
			}

			BsonDocument root = new()
			{
				["format"] = FormatVersion,
				["appVersion"] = appVersion,
				["exportedAt"] = DateTime.UtcNow,
				["collections"] = collections
			};
			return JsonSerializer.Serialize(root);
		}

		public static void Apply(string dbPath, string json, Func<string, bool> includeCollection)
		{
			BsonDocument root = JsonSerializer.Deserialize(json).AsDocument;
			if (root["format"].AsInt32 != FormatVersion)
			{
				throw new InvalidOperationException($"Unsupported sync format {root["format"]}.");
			}

			BsonDocument incoming = root["collections"].AsDocument;

			string tempPath = dbPath + ".sync-tmp";
			DeleteIfExists(tempPath);
			DeleteIfExists(LogPathFor(tempPath));

			try
			{
				if (File.Exists(dbPath))
				{
					File.Copy(dbPath, tempPath);
				}

				using (LiteDatabase db = new(tempPath))
				{
					BsonDocument? preserved = ReadPreservedSettings(db);

					foreach (string? name in db.GetCollectionNames().ToList())
					{
						if (includeCollection(name))
						{
							_ = db.DropCollection(name);
						}
					}

					foreach (KeyValuePair<string, BsonValue> kv in incoming)
					{
						if (!includeCollection(kv.Key))
						{
							continue;
						}

						List<BsonDocument> docs = [.. kv.Value.AsArray.Select(v => v.AsDocument)];
						if (docs.Count > 0)
						{
							_ = db.GetCollection(kv.Key).Insert(docs);
						}
					}

					RestorePreservedSettings(db, preserved);
					db.Checkpoint();
				}
				DeleteIfExists(LogPathFor(tempPath));

				string backupPath = dbPath + ".pre-sync.bak";
				DeleteIfExists(backupPath);
				if (File.Exists(dbPath))
				{
					File.Move(dbPath, backupPath);
				}

				File.Move(tempPath, dbPath);
			}
			finally
			{
				DeleteIfExists(tempPath);
				DeleteIfExists(LogPathFor(tempPath));
			}
		}

		private static string LogPathFor(string dbPath)
		{
			return Path.Combine(Path.GetDirectoryName(dbPath) ?? string.Empty, Path.GetFileNameWithoutExtension(dbPath) + "-log" + Path.GetExtension(dbPath));
		}

		[SuppressMessage("Design", "CA1031", Justification = "Broad catch is intentional: failures are logged or ignored so the app keeps running.")]
		private static void DeleteIfExists(string path)
		{
			try
			{
				if (File.Exists(path))
				{
					File.Delete(path);
				}
			}
			catch { }
		}

		private static BsonDocument? ReadPreservedSettings(LiteDatabase db)
		{
			BsonDocument doc = db.GetCollection("settings").FindById(1);
			if (doc == null)
			{
				return null;
			}

			BsonDocument preserved = [];
			foreach (string field in PreservedSettingsFields)
			{
				if (doc.ContainsKey(field))
				{
					preserved[field] = doc[field];
				}
			}

			return preserved;
		}

		private static void RestorePreservedSettings(LiteDatabase db, BsonDocument? preserved)
		{
			if (preserved == null)
			{
				return;
			}

			ILiteCollection<BsonDocument> col = db.GetCollection("settings");
			BsonDocument doc = col.FindById(1);
			if (doc == null)
			{
				return;
			}

			foreach (KeyValuePair<string, BsonValue> kv in preserved)
			{
				doc[kv.Key] = kv.Value;
			}

			_ = col.Update(doc);
		}
	}
}
