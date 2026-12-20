using System.Buffers.Binary;
using System.Text;

namespace Lgtm.Tests;

[TestClass]
public sealed class WebPFileTests
{
    [TestMethod]
    public void ReadsALosslessHeader() => Assert.AreEqual((960, 480), WebPFile.Size(Scratch.Webp(960, 480)));

    [TestMethod]
    public void ReadsAnExtendedHeader()
    {
        var b = new byte[40];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(b, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), 32);
        Encoding.ASCII.GetBytes("WEBPVP8X").CopyTo(b, 8);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(16), 10);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(24), 499);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(27), 299);
        Assert.AreEqual((500, 300), WebPFile.Size(b));
    }

    [TestMethod]
    public void RejectsWhatIsNotAWholeWebP()
    {
        var good = Scratch.Webp(10, 10);
        Assert.IsNull(WebPFile.Size(new byte[10]));
        Assert.IsNull(WebPFile.Size(good.AsSpan(0, good.Length - 1)));
        var png = (byte[])good.Clone();
        Encoding.ASCII.GetBytes("PNG ").CopyTo(png, 8);
        Assert.IsNull(WebPFile.Size(png));
    }

    /// <summary>An extended WebP: VP8X with the given flags, a lossless frame, then extras.</summary>
    private static byte[] Extended(byte flags, params (string Name, string Text)[] extra)
    {
        var chunks = new List<byte>();
        void Add(string name, byte[] data)
        {
            chunks.AddRange(Encoding.ASCII.GetBytes(name));
            var n = data.Length;
            chunks.AddRange([(byte)n, (byte)(n >> 8), (byte)(n >> 16), (byte)(n >> 24)]);
            chunks.AddRange(data);
            if (n % 2 == 1) chunks.Add(0);
        }
        Add("VP8X", [flags, 0, 0, 0, 9, 0, 0, 4, 0, 0]);
        Add("VP8L", [0x2f, 9, 0x40, 0x01, 0, 0, 0, 0]);
        foreach (var (name, text) in extra) Add(name, Encoding.ASCII.GetBytes(text));
        var output = new byte[12 + chunks.Count];
        Encoding.ASCII.GetBytes("RIFF").CopyTo(output, 0);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), (uint)(4 + chunks.Count));
        Encoding.ASCII.GetBytes("WEBP").CopyTo(output, 8);
        chunks.CopyTo(output, 12);
        return output;
    }

    [TestMethod]
    public void DropsExifAndXmpAndClearsTheirFlags()
    {
        var withGps = Extended(0x08 | 0x04 | 0x10, ("EXIF", "GPS 35N"), ("XMP ", "<x/>"));
        var output = WebPFile.StripMetadata(withGps)!;
        Assert.AreEqual((10, 5), WebPFile.Size(output));
        Assert.DoesNotContain("GPS", Encoding.ASCII.GetString(output));
        Assert.AreEqual(0x10, output[20]);
        Assert.IsLessThan(withGps.Length, output.Length);
    }

    [TestMethod]
    public void LeavesAFileWithoutMetadataAsItIs()
    {
        var plain = Extended(0x10);
        Assert.AreSame(plain, WebPFile.StripMetadata(plain));
    }

    [TestMethod]
    public void RejectsChunksThatRunPastTheEnd()
    {
        var bad = Extended(0x08, ("EXIF", "abcd"));
        BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(bad.Length - 8), 999);
        Assert.IsNull(WebPFile.StripMetadata(bad));
    }
}
