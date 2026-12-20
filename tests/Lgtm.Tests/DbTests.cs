using Microsoft.Data.Sqlite;

namespace Lgtm.Tests;

[TestClass]
public sealed class DbTests
{
    [TestMethod]
    public void MigratesADatabaseMadeBeforeMigrationsWithoutLosingRows()
    {
        var dir = Directory.CreateTempSubdirectory("lgtm-test-").FullName;
        var path = Path.Combine(dir, "lgtm.db");
        try
        {
            using (var c = new SqliteConnection($"Data Source={path}"))
            {
                c.Open();
                c.Exec("CREATE TABLE lImage (id INTEGER PRIMARY KEY AUTOINCREMENT, fileName TEXT NOT NULL UNIQUE, userKey TEXT NOT NULL, createdAt INTEGER NOT NULL)");
                c.Exec("INSERT INTO lImage (fileName, userKey, createdAt) VALUES ('a', 'u', 1)");
            }
            var db = new Db(path);
            using var after = db.Open();
            var version = after.Long("PRAGMA user_version");
            _ = new Db(path);
            Assert.AreEqual(version, after.Long("PRAGMA user_version"));
            Assert.AreEqual("a:", string.Join(",", after.Rows("SELECT fileName, width FROM lImage", r => $"{r.GetString(0)}:{r.NullableLong(1)}")));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(dir, recursive: true);
        }
    }
}
