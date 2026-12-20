using Microsoft.Data.Sqlite;

namespace Lgtm;

public sealed record Folder(long Id, string Name, long Images);

/// <summary>Flat folders, one per image, owned by one account.</summary>
public sealed class Folders(Db db)
{
    public const int NameMax = 40;
    /// <summary>More than anyone ticks on one page; bounds the work of one move request.</summary>
    public const int MoveMax = 1000;

    public List<Folder> List(string userKey)
    {
        using var c = db.Open();
        return c.Rows("""
            SELECT folder.id, folder.name, (SELECT COUNT(*) FROM lImage WHERE lImage.folderId = folder.id)
            FROM folder WHERE userKey = ? ORDER BY name COLLATE NOCASE, id
            """, r => new Folder(r.GetInt64(0), r.GetString(1), r.GetInt64(2)), userKey);
    }

    /// <summary>Answers 404 for someone else's folder too, so ids reveal nothing.</summary>
    public void Require(long id, string userKey)
    {
        using var c = db.Open();
        if (c.Long("SELECT COUNT(*) FROM folder WHERE id = ? AND userKey = ?", id, userKey) == 0)
            throw new HttpError(404, "フォルダが見つかりません");
    }

    private static string CheckName(string? name)
    {
        var trimmed = name?.Trim() ?? "";
        if (trimmed == "") throw new HttpError(400, "フォルダの名前を入れてください");
        if (trimmed.EnumerateRunes().Count() > NameMax) throw new HttpError(400, $"フォルダの名前は {NameMax} 文字までです");
        return trimmed;
    }

    private static bool Taken(SqliteException e) => e.SqliteErrorCode == 19 && e.Message.Contains("UNIQUE", StringComparison.Ordinal);

    public Folder Create(string userKey, string? name)
    {
        var checkedName = CheckName(name);
        using var c = db.Open();
        try
        {
            var id = c.Rows("INSERT INTO folder (userKey, name, createdAt) VALUES (?, ?, ?) RETURNING id", r => r.GetInt64(0), userKey, checkedName, Images.Now())[0];
            return new Folder(id, checkedName, 0);
        }
        catch (SqliteException e) when (Taken(e))
        {
            throw new HttpError(409, "同じ名前のフォルダがあります");
        }
    }

    public void Rename(long id, string userKey, string? name)
    {
        var checkedName = CheckName(name);
        Require(id, userKey);
        using var c = db.Open();
        try
        {
            c.Exec("UPDATE folder SET name = ? WHERE id = ?", checkedName, id);
        }
        catch (SqliteException e) when (Taken(e))
        {
            throw new HttpError(409, "同じ名前のフォルダがあります");
        }
    }

    /// <summary>
    /// Its images go back to no folder rather than being deleted: they may be
    /// embedded in pull requests. Answers how many were moved out.
    /// </summary>
    public int Delete(long id, string userKey)
    {
        Require(id, userKey);
        using var c = db.Open();
        var moved = 0;
        c.Transaction(() =>
        {
            moved = c.Exec("UPDATE lImage SET folderId = NULL WHERE folderId = ?", id);
            c.Exec("DELETE FROM folder WHERE id = ?", id);
        });
        return moved;
    }

    /// <summary>Moves the caller's own images; anyone else's are left alone.</summary>
    public int Move(IReadOnlyList<string> fileNames, long? folderId, string userKey)
    {
        if (folderId is { } f) Require(f, userKey);
        using var c = db.Open();
        var moved = 0;
        c.Transaction(() =>
        {
            foreach (var name in fileNames)
                moved += c.Exec("UPDATE lImage SET folderId = ? WHERE fileName = ? AND userKey = ?", folderId, name, userKey);
        });
        return moved;
    }
}
