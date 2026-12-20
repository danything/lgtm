using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;

namespace Lgtm.Groups;

/// <summary>
/// Runs the model over new pictures one at a time on a thread of its own
/// (grouping waits, page requests should not), and at every start regroups and
/// retags the stored embeddings, which needs no model.
/// </summary>
internal sealed class Grouping(Db db, Settings settings, ILogger<Grouping> log) : IDisposable
{
    private readonly Lock gate = new();
    private readonly Queue<string> queue = new();
    private bool busy;
    private Task done = Task.CompletedTask;
    private Clip? clip;
    private ModelUnavailableException? unavailable;

    // How tags score across the pictures, as of the last start; a new picture is
    // tagged against these until the next one.
    private TagStats? tagStats;

    /// <summary>For tests: stands in for the model.</summary>
    internal Func<byte[], float[]>? Embedder { get; set; }

    private float[] Embed(byte[] webp)
    {
        if (Embedder is { } fake) return fake(webp);
        if (unavailable is not null) throw unavailable;
        try
        {
            clip ??= Clip.Load(settings.ModelDir, Resources.Read("lgtm.webp"));
        }
        catch (ModelUnavailableException e)
        {
            unavailable = e;
            throw;
        }
        return clip.Embed(webp);
    }

    private static float[] Floats(byte[] blob) => MemoryMarshal.Cast<byte, float>(blob).ToArray();

    private static byte[] Blob(float[] e) => MemoryMarshal.AsBytes(e.AsSpan()).ToArray();

    /// <summary>Replaces the picture's tags; run inside a transaction.</summary>
    private void WriteTags(SqliteConnection c, long id, float[] e)
    {
        c.Exec("DELETE FROM lImageTag WHERE imageId = ?", id);
        // Only onto a picture still there: one deleted since its embedding was read
        // (retag works from a snapshot) has had its tags cleared by the trigger.
        foreach (var t in Tags.Pick(e, tagStats))
            c.Exec("INSERT INTO lImageTag (tag, imageId, score) SELECT ?, id, ? FROM lImage WHERE id = ?", t.Word, t.Score, id);
    }

    /// <summary>
    /// Puts the picture in one dupKey with every copy of the same shot: the
    /// smallest key among them and its own id. Clusters it bridges are merged, so
    /// the order pictures are keyed in does not matter.
    /// </summary>
    private static void MarkDuplicate(SqliteConnection c, string fileName)
    {
        var me = c.Rows("SELECT id, width, height, embedding FROM lImage WHERE fileName = ?",
            r => (Id: r.GetInt64(0), Width: r.NullableLong(1), Height: r.NullableLong(2), Embedding: r.NullableBlob(3)), fileName)
            .FirstOrDefault();
        if (me.Embedding is null) return;
        var keys = new SortedSet<long>();
        if (me.Width is > 0 && me.Height is > 0)
        {
            var e = Floats(me.Embedding);
            // Copies keep their proportions; this also keeps the scan short.
            var peers = c.Rows("""
                SELECT dupKey, embedding FROM lImage
                WHERE id != ? AND dupKey IS NOT NULL AND embedding IS NOT NULL
                  AND height > 0 AND abs(width * 1.0 / height - ?) < 0.01
                """, r => (DupKey: r.GetInt64(0), Embedding: (byte[])r.GetValue(1)), me.Id, (double)me.Width.Value / me.Height.Value);
            foreach (var p in peers)
                if (Score.Cosine(e, Floats(p.Embedding)) >= Classify.SameShot) keys.Add(p.DupKey);
        }
        var key = Math.Min(me.Id, keys.Count > 0 ? keys.Min : long.MaxValue);
        object?[] args = [key, me.Id, .. keys.Cast<object?>()];
        var list = keys.Count > 0 ? string.Join(",", keys.Select(_ => "?")) : "NULL";
        c.Exec($"UPDATE lImage SET dupKey = ? WHERE id = ? OR dupKey IN ({list})", args);
    }

    private void Work()
    {
        try
        {
            using var c = db.Open();
            while (true)
            {
                string? name;
                lock (gate)
                {
                    if (!queue.TryDequeue(out name))
                    {
                        // Cleared in the same lock the queue is found empty, so a call
                        // right after cannot land in a queue nobody is working on.
                        busy = false;
                        return;
                    }
                }
                try
                {
                    var e = Embed(File.ReadAllBytes(Path.Combine(settings.ImagesDir, name)));
                    var (grp, scene) = Classify.Of(e);
                    c.Transaction(() =>
                    {
                        var id = c.Rows("UPDATE lImage SET grp = ?, scene = ?, embedding = ? WHERE fileName = ? RETURNING id",
                            r => (long?)r.GetInt64(0), grp, scene, Blob(e), name).FirstOrDefault();
                        // Deleted while the model looked at it.
                        if (id is { } found) WriteTags(c, found, e);
                    });
                    MarkDuplicate(c, name);
                }
                catch (ModelUnavailableException e)
                {
                    // Left ungrouped; the next start tries again. Without the model there
                    // is nothing to try, so say so once.
                    log.LogError("grouping is off: {Message}", e.Message);
                    lock (gate)
                    {
                        queue.Clear();
                        busy = false;
                    }
                    return;
                }
                catch (Exception e)
                {
                    log.LogError(e, "could not group {Name}", name);
                }
            }
        }
        catch (Exception e)
        {
            log.LogError(e, "grouping stopped");
            lock (gate) busy = false;
        }
    }

    /// <summary>Groups these one at a time, after anything already waiting.</summary>
    public Task GroupLater(IEnumerable<string> fileNames)
    {
        lock (gate)
        {
            foreach (var f in fileNames) queue.Enqueue(f);
            if (!busy)
            {
                busy = true;
                done = Task.Factory.StartNew(Work, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            }
            return done;
        }
    }

    private sealed class Shot
    {
        public long Id;
        public required string FileName;
        public long? Width;
        public long? Height;
        public float[]? E;
        public long? DupKey;
        public double Ratio;
    }

    /// <summary>
    /// Regroups and retags every stored embedding (prompts may have changed) and
    /// keys the copies not keyed yet, then queues the pictures that have no
    /// embedding: new since the last start, or from before groups.
    /// </summary>
    public Task Start()
    {
        using var c = db.Open();
        var rows = c.Rows("SELECT id, fileName, width, height, embedding, dupKey FROM lImage ORDER BY createdAt, id", r =>
        {
            var s = new Shot
            {
                Id = r.GetInt64(0),
                FileName = r.GetString(1),
                Width = r.NullableLong(2),
                Height = r.NullableLong(3),
                E = r.NullableBlob(4) is { } b ? Floats(b) : null,
                DupKey = r.NullableLong(5),
            };
            // NaN for a size not known yet: it matches nothing, as in MarkDuplicate.
            s.Ratio = s.Width is > 0 && s.Height is > 0 ? (double)s.Width.Value / s.Height.Value : double.NaN;
            return s;
        });
        var shots = rows.Where(r => r.E is not null).ToList();
        KeyCopies(shots);
        c.Transaction(() =>
        {
            foreach (var s in shots)
            {
                var (grp, scene) = Classify.Of(s.E);
                c.Exec("UPDATE lImage SET grp = ?, scene = ?, dupKey = ? WHERE id = ?", grp, scene, s.DupKey, s.Id);
            }
        });
        Retag(c, shots);
        // Newest first, so the top page fills in from where people look.
        return GroupLater(rows.Where(r => r.E is null).Select(r => r.FileName).Reverse());
    }

    private const int Slice = 100;

    /// <summary>
    /// Every picture's tags again, as the vocabulary may have changed: first how
    /// each tag scores across them all, then each picture against that. Search
    /// keeps working throughout, on the old tags until a picture's new ones land;
    /// a word taken out of the vocabulary goes with them. In slices, so the
    /// writer lock is let go between them.
    /// </summary>
    private void Retag(SqliteConnection c, List<Shot> shots)
    {
        var stats = new Tags.StatsBuilder();
        foreach (var s in shots) stats.Add(Tags.Cosines(s.E));
        tagStats = stats.Done();
        foreach (var slice in shots.Chunk(Slice))
            c.Transaction(() =>
            {
                foreach (var s in slice) WriteTags(c, s.Id, s.E!);
            });
    }

    /// <summary>
    /// MarkDuplicate for every picture not keyed yet, in memory: one query per
    /// picture made the first start take minutes.
    /// </summary>
    private static void KeyCopies(List<Shot> shots)
    {
        var keyed = shots.Where(s => s.DupKey is not null).ToList();
        foreach (var s in shots)
        {
            if (s.DupKey is not null) continue;
            var keys = new HashSet<long>();
            foreach (var p in keyed)
                if (Math.Abs(p.Ratio - s.Ratio) < 0.01 && Score.Cosine(s.E, p.E) >= Classify.SameShot)
                    keys.Add(p.DupKey!.Value);
            var key = keys.Count > 0 ? Math.Min(s.Id, keys.Min()) : s.Id;
            foreach (var p in keyed)
                if (keys.Contains(p.DupKey!.Value)) p.DupKey = key;
            s.DupKey = key;
            keyed.Add(s);
        }
    }

    public void Dispose() => clip?.Dispose();
}
