using System.Text;
using Microsoft.Data.Sqlite;

namespace Lgtm;

/// <summary>
/// The SQLite file the Bun version made, as it is. A connection per use from
/// the pool; WAL, and a writer waits up to 5s for another (old and new pods
/// share the file during a rollout).
/// </summary>
public sealed class Db
{
    private readonly string connectionString;

    public Db(string path)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (dir is not null) Directory.CreateDirectory(dir);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 5 }.ToString();
        using var c = Open();
        c.Exec("PRAGMA journal_mode = WAL");
        Migrate(c);
    }

    public SqliteConnection Open()
    {
        var c = new SqliteConnection(connectionString);
        c.Open();
        return c;
    }

    /// <summary>
    /// Schema changes in order; PRAGMA user_version counts how many have run.
    /// The same steps as the Bun version, which made the files in use.
    /// </summary>
    private static readonly Action<SqliteConnection>[] Migrations =
    [
        c =>
        {
            // No GitHub token is kept: it is used once, in the callback.
            c.Exec("CREATE TABLE IF NOT EXISTS ghUser (key TEXT PRIMARY KEY, githubId TEXT NOT NULL UNIQUE, login TEXT NOT NULL)");
            c.Exec("""
                CREATE TABLE IF NOT EXISTS lImage (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    fileName TEXT NOT NULL UNIQUE,
                    userKey TEXT NOT NULL,
                    createdAt INTEGER NOT NULL,
                    width INTEGER,
                    height INTEGER
                )
                """);
            // Older tables lack the size; BackfillImageSizes fills it in.
            if (!c.Strings("SELECT name FROM pragma_table_info('lImage')").Contains("width"))
            {
                c.Exec("ALTER TABLE lImage ADD COLUMN width INTEGER");
                c.Exec("ALTER TABLE lImage ADD COLUMN height INTEGER");
            }
            c.Exec("CREATE INDEX IF NOT EXISTS lImage_userKey ON lImage(userKey)");
            c.Exec("CREATE TABLE IF NOT EXISTS admin (userKey TEXT PRIMARY KEY, grantedAt INTEGER NOT NULL, grantedBy TEXT NOT NULL)");
        },
        c =>
        {
            // Flat, one per image, owned by one account. Deleting one unfiles its images.
            c.Exec("""
                CREATE TABLE folder (
                    id INTEGER PRIMARY KEY AUTOINCREMENT,
                    userKey TEXT NOT NULL,
                    name TEXT NOT NULL COLLATE NOCASE,
                    createdAt INTEGER NOT NULL,
                    UNIQUE (userKey, name)
                )
                """);
            c.Exec("ALTER TABLE lImage ADD COLUMN folderId INTEGER");
            c.Exec("CREATE INDEX lImage_folderId ON lImage(folderId)");
        },
        c =>
        {
            // The top page's group, guessed from the picture. The embedding is kept
            // so changing a group's prompts regroups without running the model.
            c.Exec("ALTER TABLE lImage ADD COLUMN grp TEXT");
            c.Exec("ALTER TABLE lImage ADD COLUMN embedding BLOB");
            c.Exec("CREATE INDEX lImage_grp ON lImage(grp, createdAt)");
        },
        c =>
        {
            // 人 by scene, and which copies of one shot belong together: the top page
            // shows only the newest of each dupKey. Both come from the embedding.
            c.Exec("ALTER TABLE lImage ADD COLUMN scene TEXT");
            c.Exec("ALTER TABLE lImage ADD COLUMN dupKey INTEGER");
            c.Exec("CREATE INDEX lImage_dupKey ON lImage(dupKey, createdAt)");
        },
        c =>
        {
            // Search words, picked from the embedding (Groups/Tags.cs) and rewritten
            // with the groups at every start. They go with their picture.
            c.Exec("""
                CREATE TABLE lImageTag (
                    tag TEXT NOT NULL,
                    imageId INTEGER NOT NULL,
                    score REAL NOT NULL,
                    PRIMARY KEY (tag, imageId)
                ) WITHOUT ROWID
                """);
            c.Exec("CREATE INDEX lImageTag_imageId ON lImageTag(imageId)");
            c.Exec("""
                CREATE TRIGGER lImage_untag AFTER DELETE ON lImage BEGIN
                    DELETE FROM lImageTag WHERE imageId = old.id;
                END
                """);
        },
        c =>
        {
            // Rows carry their embedding, a page each, so a scan reads the whole file.
            // These let the top page count its groups and list the newest without one.
            c.Exec("CREATE INDEX IF NOT EXISTS lImage_shown ON lImage(grp, scene, dupKey)");
            c.Exec("CREATE INDEX IF NOT EXISTS lImage_createdAt ON lImage(createdAt)");
        },
    ];

    /// <summary>Immediate, so two pods starting together cannot both run the same step.</summary>
    private static void Migrate(SqliteConnection c) => c.Transaction(() =>
    {
        var done = (int)c.Long("PRAGMA user_version");
        for (var i = done; i < Migrations.Length; i++) Migrations[i](c);
        c.Exec($"PRAGMA user_version = {Migrations.Length}");
    });
}

/// <summary>Statements with ? placeholders, bound in order.</summary>
public static class Sql
{
    public static SqliteCommand Command(this SqliteConnection c, string sql, params object?[] args)
    {
        var cmd = c.CreateCommand();
        var text = new StringBuilder(sql.Length + args.Length * 3);
        var n = 0;
        foreach (var ch in sql)
        {
            if (ch != '?')
            {
                text.Append(ch);
                continue;
            }
            var name = "$p" + n;
            text.Append(name);
            cmd.Parameters.AddWithValue(name, args[n] ?? DBNull.Value);
            n++;
        }
        if (n != args.Length) throw new ArgumentException($"{n} placeholders for {args.Length} values");
        cmd.CommandText = text.ToString();
        return cmd;
    }

    /// <summary>
    /// BEGIN IMMEDIATE ... COMMIT, written out rather than BeginTransaction so the
    /// commands inside need not carry it.
    /// </summary>
    public static void Transaction(this SqliteConnection c, Action body)
    {
        c.Exec("BEGIN IMMEDIATE");
        try
        {
            body();
            c.Exec("COMMIT");
        }
        catch
        {
            c.Exec("ROLLBACK");
            throw;
        }
    }

    public static int Exec(this SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = c.Command(sql, args);
        return cmd.ExecuteNonQuery();
    }

    public static long Long(this SqliteConnection c, string sql, params object?[] args)
    {
        using var cmd = c.Command(sql, args);
        return Convert.ToInt64(cmd.ExecuteScalar() ?? 0L, System.Globalization.CultureInfo.InvariantCulture);
    }

    public static List<string> Strings(this SqliteConnection c, string sql, params object?[] args) =>
        c.Rows(sql, r => r.GetString(0), args);

    public static List<T> Rows<T>(this SqliteConnection c, string sql, Func<SqliteDataReader, T> read, params object?[] args)
    {
        using var cmd = c.Command(sql, args);
        using var r = cmd.ExecuteReader();
        var rows = new List<T>();
        while (r.Read()) rows.Add(read(r));
        return rows;
    }

    public static string? NullableString(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetString(i);
    public static long? NullableLong(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : r.GetInt64(i);
    public static byte[]? NullableBlob(this SqliteDataReader r, int i) => r.IsDBNull(i) ? null : (byte[])r.GetValue(i);
}
