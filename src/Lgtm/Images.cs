using Lgtm.Groups;
using Microsoft.Data.Sqlite;

namespace Lgtm;

/// <summary>A tile: what the gallery needs of a picture.</summary>
public sealed record ImageItem(string Name, bool IsDeletable, long Width, long Height, long? FolderId);

public sealed record Section(string Key, string Label, long Count);

/// <summary>A folder's id, "none" for images in no folder, or null for all.</summary>
public readonly record struct FolderFilter(long? Id, bool None)
{
    public static FolderFilter? Parse(string? value)
    {
        if (value == "none") return new FolderFilter(null, true);
        // Number("") is 0 and Number(" 3 ") is 3 in JS; both rules kept.
        var text = value?.Trim();
        if (text is null) return null;
        if (text.Length == 0) return null;
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
            && d == Math.Floor(d) && d > 0 && d <= 9007199254740991
            ? new FolderFilter((long)d, false)
            : null;
    }
}

/// <summary>What narrows the top page: a group, a scene of 人, words to search.</summary>
public sealed record TopFilter(string? Group = null, string? Scene = null, string? Q = null);

/// <summary>An upload the browser could not have made; the status says which way.</summary>
public sealed class HttpError(int status, string message) : Exception(message)
{
    public int Status { get; } = status;
}

public static class Limits
{
    /// <summary>Longest side of a stored image.</summary>
    public const int MaxSide = 960;
    /// <summary>Largest converted file the server keeps.</summary>
    public const long MaxUploadBytes = 30 * 1024 * 1024;
    /// <summary>Tiles in the server-rendered page; the gallery fetches more as needed.</summary>
    public const int FirstLimit = 12;
    /// <summary>Tiles per later fetch. The server caps at it and a shorter answer means the end.</summary>
    public const int PerPage = 30;
    /// <summary>Tiles each row of the top page starts with.</summary>
    public const int StripLimit = 20;
    /// <summary>Longer is cut; nobody types more into a search box.</summary>
    public const int MaxQuery = 100;

    public static string Mb(long bytes) => $"{Math.Round(bytes / 1024.0 / 1024.0, MidpointRounding.AwayFromZero)}MB";

    /// <summary>The words to search for, or null for none.</summary>
    public static string? ParseQuery(string? value)
    {
        var t = value?.Trim();
        if (string.IsNullOrEmpty(t)) return null;
        return t.Length > MaxQuery ? t[..MaxQuery] : t;
    }
}

/// <summary>The pictures: stored as files under fresh uuid names, listed from SQLite.</summary>
public sealed class Images(Db db, Settings settings, ILogger<Images> log)
{
    public string PathOf(string fileName) => Path.Combine(settings.ImagesDir, fileName);

    /// <summary>
    /// The stored file for a name from a URL, or null when there is none. The name
    /// must be a bare file name that resolves inside ImagesDir.
    /// </summary>
    public string? FileOf(string fileName)
    {
        if (fileName.Contains('\0') || Path.GetFileName(fileName) != fileName) return null;
        var dir = Path.GetFullPath(settings.ImagesDir) + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(dir, fileName));
        if (!path.StartsWith(dir, StringComparison.Ordinal)) return null;
        return File.Exists(path) ? path : null;
    }

    /// <summary>
    /// Keeps WebPs the browser already stamped, answering with their names in
    /// order. All are checked before any is written, and a failed write undoes the
    /// batch. Whether LGTM is really on them cannot be checked here.
    /// </summary>
    public async Task<List<string>> Create(IReadOnlyList<IFormFile> files, string userKey, long? folderId)
    {
        if (files.Count == 0) throw new HttpError(400, "画像を選んでください");
        var checkedFiles = new List<(byte[] Bytes, int Width, int Height)>();
        foreach (var file in files)
        {
            if (file.Length > Limits.MaxUploadBytes)
                throw new HttpError(413, $"画像が大きすぎます ({Limits.Mb(Limits.MaxUploadBytes)} まで)");
            using var m = new MemoryStream();
            await file.CopyToAsync(m);
            var raw = m.ToArray();
            var size = WebPFile.Size(raw);
            var bytes = size is null ? null : WebPFile.StripMetadata(raw);
            if (size is not { } s || bytes is null) throw new HttpError(415, "画像の形式が正しくありません");
            if (s.Width > Limits.MaxSide || s.Height > Limits.MaxSide)
                throw new HttpError(422, $"画像の縦横が大きすぎます ({Limits.MaxSide}px まで)");
            checkedFiles.Add((bytes, s.Width, s.Height));
        }

        var written = new List<string>();
        try
        {
            Directory.CreateDirectory(settings.ImagesDir);
            foreach (var (bytes, _, _) in checkedFiles) written.Add(await Write(bytes));
            using var c = db.Open();
            c.Transaction(() =>
            {
                for (var i = 0; i < checkedFiles.Count; i++)
                    // A folder deleted while this was uploading leaves the image unfiled.
                    c.Exec("INSERT INTO lImage (fileName, userKey, createdAt, width, height, folderId) VALUES (?, ?, ?, ?, ?, (SELECT id FROM folder WHERE id = ? AND userKey = ?))",
                        written[i], userKey, Now(), checkedFiles[i].Width, checkedFiles[i].Height, folderId, userKey);
            });
            return written;
        }
        catch (Exception e)
        {
            log.LogError(e, "could not store an upload");
            written.ForEach(Remove);
            throw new HttpError(500, "画像を保存できませんでした");
        }
    }

    public static long Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

    /// <summary>Writes under a fresh uuid name and answers with it.</summary>
    private async Task<string> Write(byte[] bytes)
    {
        // Bounded so a broken check that always says "taken" fails loudly.
        for (var i = 0; i < 5; i++)
        {
            var name = $"{Guid.NewGuid()}.webp";
            FileStream f;
            try
            {
                f = new FileStream(PathOf(name), FileMode.CreateNew, FileAccess.Write);
            }
            catch (IOException) when (File.Exists(PathOf(name)))
            {
                continue;
            }
            // Once the name is ours, a failed write (a full disk) takes the half file with it.
            try
            {
                await using (f) await f.WriteAsync(bytes);
                return name;
            }
            catch
            {
                Remove(name);
                throw;
            }
        }
        throw new IOException("Could not mint an unused file name in 5 attempts");
    }

    /// <summary>Already gone counts as removed; any other failure is logged, not thrown.</summary>
    public void Remove(string fileName)
    {
        try
        {
            File.Delete(PathOf(fileName));
        }
        catch (Exception e)
        {
            log.LogError(e, "could not remove {FileName}", fileName);
        }
    }

    public bool Delete(string fileName, string userKey)
    {
        using var c = db.Open();
        var changes = c.Exec("DELETE FROM lImage WHERE fileName = ? AND userKey = ?", fileName, userKey);
        if (changes > 0) Remove(fileName);
        return changes > 0;
    }

    /// <summary>Rows first: a stray file is invisible, a row without its file is a 404 tile.</summary>
    public int DeleteAll(SqliteConnection c, string userKey)
    {
        // One statement, so an upload landing in between cannot lose its row.
        var rows = c.Strings("DELETE FROM lImage WHERE userKey = ? RETURNING fileName", userKey);
        rows.ForEach(Remove);
        return rows.Count;
    }

    /// <summary>Fills in sizes for rows stored before they were recorded.</summary>
    public void BackfillSizes()
    {
        using var c = db.Open();
        foreach (var name in c.Strings("SELECT fileName FROM lImage WHERE width IS NULL"))
        {
            try
            {
                if (WebPFile.Size(File.ReadAllBytes(PathOf(name))) is not { } s) continue;
                c.Exec("UPDATE lImage SET width = ?, height = ? WHERE fileName = ?", s.Width, s.Height, name);
            }
            catch (IOException)
            {
                // Left NULL; the gallery shows a square for it.
            }
        }
    }

    private static string Marks(int n) => string.Join(",", Enumerable.Repeat("?", n));

    private sealed record Search(List<List<string>> Terms, List<string> Where, List<object?> Params);

    /// <summary>
    /// The conditions for pictures a search finds: a tag for every word of it.
    /// Null when some word is no tag, so nothing can match.
    /// </summary>
    private static Search? SearchWhere(string q)
    {
        var terms = Tags.For(q);
        if (terms.Count == 0 || terms.Any(t => t.Count == 0)) return null;
        return new Search(terms,
            [.. terms.Select(t => $"id IN (SELECT imageId FROM lImageTag WHERE tag IN ({Marks(t.Count)}))")],
            [.. terms.SelectMany(t => t)]);
    }

    // The top page shows one picture per shot: the newest of its dupKey.
    private const string NewestCopy = """
        (dupKey IS NULL OR id = (SELECT d.id FROM lImage d
          WHERE d.dupKey = lImage.dupKey ORDER BY d.createdAt DESC, d.id DESC LIMIT 1))
        """;

    /// <summary>
    /// Paged by offset so the gallery can ask for what comes after the tiles it
    /// has. <paramref name="folder"/> only narrows one owner's images (find), who
    /// sees every copy; <paramref name="top"/> narrows the top page.
    /// </summary>
    public List<ImageItem> Get(int offset, int limit, bool find, string? userKey, FolderFilter? folder = null, TopFilter? top = null)
    {
        top ??= new TopFilter();
        var where = new List<string>();
        var args = new List<object?>();
        if (find)
        {
            where.Add("userKey = ?");
            args.Add(userKey ?? "");
            if (folder is { None: true }) where.Add("folderId IS NULL");
            else if (folder is { Id: { } id })
            {
                where.Add("folderId = ?");
                args.Add(id);
            }
        }
        else
        {
            where.Add(NewestCopy);
            if (top.Group is not null)
            {
                where.Add("grp = ?");
                args.Add(top.Group);
            }
            if (top.Scene is not null)
            {
                where.Add("scene = ?");
                args.Add(top.Scene);
            }
        }
        // A search ranks by how well the tags fit, newest first among equals.
        var order = "";
        if (!find && top.Q is not null)
        {
            if (SearchWhere(top.Q) is not { } s) return [];
            where.AddRange(s.Where);
            args.AddRange(s.Params);
            var all = s.Terms.SelectMany(t => t).Distinct().ToList();
            order = $"(SELECT SUM(score) FROM lImageTag t WHERE t.imageId = lImage.id AND t.tag IN ({Marks(all.Count)})) DESC, ";
            args.AddRange(all);
        }
        args.Add(limit);
        args.Add(offset);
        using var c = db.Open();
        return c.Rows($"""
            SELECT fileName, userKey, width, height, folderId FROM lImage
            {(where.Count > 0 ? "WHERE " + string.Join(" AND ", where) : "")}
            ORDER BY {order}createdAt DESC, id DESC LIMIT ? OFFSET ?
            """, r =>
        {
            var mine = r.GetString(1) == userKey;
            return new ImageItem(r.GetString(0), mine, r.NullableLong(2) ?? Limits.MaxSide, r.NullableLong(3) ?? Limits.MaxSide,
                // Folders are private, so only the owner sees which one.
                mine ? r.NullableLong(4) : null);
        }, [.. args]);
    }

    /// <summary>The groups with pictures in them, biggest first and その他 last.</summary>
    public List<Section> GroupSections(string? q) =>
        Sections(q, "grp", ["grp IS NOT NULL"], Kinds.Groups, "other");

    /// <summary>人's scenes with pictures in them, biggest first and そのほか last.</summary>
    public List<Section> SceneSections(string? q) =>
        Sections(q, "scene", ["grp = 'person'", "scene IS NOT NULL"], Kinds.Scenes, "rest");

    private List<Section> Sections(string? q, string column, string[] conditions, (string Key, string Label)[] kinds, string last)
    {
        var s = q is null ? new Search([], [], []) : SearchWhere(q);
        if (s is null) return [];
        using var c = db.Open();
        var counts = c.Rows($"""
            SELECT {column}, COUNT(*) FROM lImage
            WHERE {string.Join(" AND ", [.. conditions, NewestCopy, .. s.Where])}
            GROUP BY {column}
            """, r => (Key: r.GetString(0), Count: r.GetInt64(1)), [.. s.Params]).ToDictionary(x => x.Key, x => x.Count);
        return
        [
            .. kinds.Select(k => new Section(k.Key, k.Label, counts.GetValueOrDefault(k.Key)))
                .Where(x => x.Count > 0)
                .OrderBy(x => x.Key == last ? 1 : 0)
                .ThenByDescending(x => x.Count),
        ];
    }

    /// <summary>One picture's tags, best first, as the tag shows them (Tags.Words' first). Empty for an unknown name.</summary>
    public List<string> TagsOf(string fileName)
    {
        using var c = db.Open();
        return c.Strings("""
            SELECT tag FROM lImageTag JOIN lImage ON lImage.id = imageId
            WHERE fileName = ? ORDER BY score DESC, tag
            """, fileName);
    }

    /// <summary>The tags on the most pictures shown on the top page.</summary>
    public List<string> PopularTags(int limit)
    {
        using var c = db.Open();
        return c.Strings($"""
            SELECT tag FROM lImageTag
            WHERE imageId IN (SELECT id FROM lImage WHERE {NewestCopy}) GROUP BY tag ORDER BY COUNT(*) DESC, tag LIMIT ?
            """, limit);
    }
}
