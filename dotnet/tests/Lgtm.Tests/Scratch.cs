using System.Buffers.Binary;
using System.Text;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Lgtm.Tests;

/// <summary>A fresh directory with its own database and images folder.</summary>
internal sealed class Scratch : IDisposable
{
    public string Dir { get; } = Directory.CreateTempSubdirectory("lgtm-test-").FullName;
    public Settings Settings { get; }
    public Db Db { get; }
    public Images Images { get; }
    public Grouping Grouping { get; }

    public Scratch()
    {
        Settings = new Settings
        {
            DbPath = Path.Combine(Dir, "data", "lgtm.db"),
            ImagesDir = Path.Combine(Dir, "images"),
            ModelDir = Path.Combine(Dir, "no-model"),
            Urls = "http://127.0.0.1:0",
        };
        Directory.CreateDirectory(Settings.ImagesDir);
        Db = new Db(Settings.DbPath);
        Images = new Images(Db, Settings, NullLogger<Images>.Instance);
        Grouping = new Grouping(Db, Settings, NullLogger<Grouping>.Instance);
    }

    public int Exec(string sql, params object?[] args)
    {
        using var c = Db.Open();
        return c.Exec(sql, args);
    }

    public long Long(string sql, params object?[] args)
    {
        using var c = Db.Open();
        return c.Long(sql, args);
    }

    public Task<List<string>> Create(string userKey, params (int W, int H)[] sizes) =>
        Images.Create([.. sizes.Select(s => File(Webp(s.W, s.H)))], userKey, null);

    /// <summary>A lossless WebP header of the given size, padded to look whole.</summary>
    public static byte[] Webp(int width, int height, int extra = 0)
    {
        var body = 4 + 8 + 5 + 9 + extra;
        var output = new byte[8 + body];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(output, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), (uint)body);
        Encoding.ASCII.GetBytes("WEBPVP8L").CopyTo(output, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(16), (uint)(output.Length - 20));
        output[20] = 0x2f;
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(21), (uint)((width - 1) | ((height - 1) << 14)));
        return output;
    }

    public static FormFile File(byte[] bytes) => new(new MemoryStream(bytes), 0, bytes.Length, "files", "lgtm.webp");

    public void Dispose()
    {
        Grouping.Dispose();
        SqliteConnection.ClearAllPools();
        Directory.Delete(Dir, recursive: true);
    }
}
