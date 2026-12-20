namespace Lgtm;

public sealed record GhUser(string Key, string GithubId, string Login);

public sealed record AdminUser(string UserKey, string? Login, long Images, bool Admin, bool Fixed);

public sealed record Uploader(string UserKey, string? Login, long Images, long Latest);

public sealed record Day(string Date, long Images);

public sealed record LgtmAdmin(long Images, long Owners, long GithubUsers, List<Uploader> Uploaders, List<Day> Days);

/// <summary>Accounts (one per GitHub account, by a random key in a cookie) and who is an admin.</summary>
public sealed class Accounts(Db db, Settings settings, Images images)
{
    /// <summary>Session cookie lifetime: two weeks.</summary>
    public static readonly TimeSpan SessionMaxAge = TimeSpan.FromSeconds(1209600);

    public GhUser? Find(string? key)
    {
        if (key is null) return null;
        using var c = db.Open();
        return c.Rows("SELECT key, githubId, login FROM ghUser WHERE key = ?", r => new GhUser(r.GetString(0), r.GetString(1), r.GetString(2)), key)
            .FirstOrDefault();
    }

    /// <summary>Without this check any cookie value would be a working identity.</summary>
    public bool Exists(string key) => Find(key) is not null;

    /// <summary>The signed-in account's key, or a 401.</summary>
    public string Require(HttpRequest req) =>
        req.Cookies["key"] is { } key && Exists(key) ? key : throw new HttpError(401, "ログインしてください");

    /// <summary>The key for this GitHub account: last time's, so its images stay its own, or a new one.</summary>
    public string SignIn(string githubId, string login)
    {
        using var c = db.Open();
        var existing = c.Strings("SELECT key FROM ghUser WHERE githubId = ?", githubId).FirstOrDefault();
        if (existing is not null)
        {
            c.Exec("UPDATE ghUser SET login = ? WHERE githubId = ?", login, githubId);
            return existing;
        }
        // Bounded so a broken check that always says "taken" fails loudly.
        for (var i = 0; i < 5; i++)
        {
            var key = Guid.NewGuid().ToString();
            if (Exists(key)) continue;
            c.Exec("INSERT INTO ghUser (key, githubId, login) VALUES (?, ?, ?)", key, githubId, login);
            return key;
        }
        throw new InvalidOperationException("Could not mint an unused session key in 5 attempts");
    }

    /// <summary>
    /// Admins named in ADMIN_GH_LOGINS. The app cannot revoke them, so they are the
    /// way back in when a granted admin was a mistake.
    /// </summary>
    public bool IsEnvAdmin(string? key) => Find(key)?.Login is { } login && settings.AdminLogins.Contains(login);

    /// <summary>Named in the environment, or granted from the admin page.</summary>
    public bool IsAdmin(string? key)
    {
        if (key is null) return false;
        if (IsEnvAdmin(key)) return true;
        using var c = db.Open();
        return c.Long("SELECT COUNT(*) FROM admin WHERE userKey = ?", key) > 0;
    }

    /// <summary>Signed-in accounts and image owners; owners from before GitHub have no login.</summary>
    public List<AdminUser> Users()
    {
        using var c = db.Open();
        return c.Rows("""
            SELECT k.key, ghUser.login,
                   (SELECT COUNT(*) FROM lImage WHERE lImage.userKey = k.key),
                   (SELECT COUNT(*) FROM admin WHERE admin.userKey = k.key)
            FROM (SELECT key FROM ghUser UNION SELECT userKey AS key FROM lImage) k
            LEFT JOIN ghUser ON ghUser.key = k.key
            ORDER BY 3 DESC, k.key
            LIMIT 200
            """, r => (Key: r.GetString(0), Login: r.NullableString(1), Images: r.GetInt64(2), Granted: r.GetInt64(3)))
            .Select(r =>
            {
                var isFixed = IsEnvAdmin(r.Key);
                return new AdminUser(r.Key, r.Login, r.Images, isFixed || r.Granted > 0, isFixed);
            })
            .ToList();
    }

    /// <summary>The reason it could not be done, or null if it was.</summary>
    public string? SetAdmin(string userKey, bool admin, string by)
    {
        if (!Exists(userKey)) return "そのユーザーは存在しません";
        // Would lock you out of the page needed to put it back.
        if (!admin && userKey == by) return "自分の権限は解除できません";
        if (!admin && IsEnvAdmin(userKey)) return "環境変数で指定された管理者です";
        using var c = db.Open();
        if (admin) c.Exec("INSERT OR IGNORE INTO admin (userKey, grantedAt, grantedBy) VALUES (?, ?, ?)", userKey, Images.Now(), by);
        else c.Exec("DELETE FROM admin WHERE userKey = ?", userKey);
        return null;
    }

    /// <summary>
    /// Removes an account with its admin grant, folders and images. The images go
    /// too, or the account would live on as their owner.
    /// </summary>
    public (string? Error, int Images) Delete(string userKey, string by)
    {
        using var c = db.Open();
        var owner = Exists(userKey) || c.Long("SELECT COUNT(*) FROM lImage WHERE userKey = ?", userKey) > 0;
        if (!owner) return ("そのユーザーは存在しません", 0);
        if (userKey == by) return ("自分自身は削除できません", 0);
        if (IsEnvAdmin(userKey)) return ("環境変数で指定された管理者です", 0);
        var removed = images.DeleteAll(c, userKey);
        c.Transaction(() =>
        {
            c.Exec("DELETE FROM admin WHERE userKey = ?", userKey);
            c.Exec("DELETE FROM ghUser WHERE key = ?", userKey);
            c.Exec("DELETE FROM folder WHERE userKey = ?", userKey);
        });
        return (null, removed);
    }

    /// <summary>Days in the daily table.</summary>
    private const int Days = 30;

    public LgtmAdmin Stats()
    {
        using var c = db.Open();
        // The key is a session credential, so only its start is shown.
        var uploaders = c.Rows("""
            SELECT lImage.userKey, ghUser.login, COUNT(*) AS images, MAX(lImage.createdAt)
            FROM lImage LEFT JOIN ghUser ON ghUser.key = lImage.userKey
            GROUP BY lImage.userKey ORDER BY images DESC LIMIT 50
            """, r => new Uploader(r.GetString(0)[..Math.Min(8, r.GetString(0).Length)], r.NullableString(1), r.GetInt64(2), r.GetInt64(3)));
        var days = c.Rows($"""
            SELECT date(createdAt / 1000, 'unixepoch', '+9 hours') AS date, COUNT(*)
            FROM lImage GROUP BY date ORDER BY date DESC LIMIT {Days}
            """, r => new Day(r.GetString(0), r.GetInt64(1)));
        return new LgtmAdmin(c.Long("SELECT COUNT(*) FROM lImage"), c.Long("SELECT COUNT(DISTINCT userKey) FROM lImage"),
            c.Long("SELECT COUNT(*) FROM ghUser"), uploaders, days);
    }
}
