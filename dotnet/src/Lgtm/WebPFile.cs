using System.Buffers.Binary;

namespace Lgtm;

/// <summary>What the server checks of an upload, from the bytes alone.</summary>
public static class WebPFile
{
    private static bool Tag(ReadOnlySpan<byte> b, int at, string tag) =>
        b[at] == tag[0] && b[at + 1] == tag[1] && b[at + 2] == tag[2] && b[at + 3] == tag[3];

    /// <summary>
    /// Width and height from a WebP header, or null when the bytes are not a whole
    /// WebP. The first chunk is VP8X (extended), "VP8 " (lossy) or VP8L (lossless).
    /// </summary>
    public static (int Width, int Height)? Size(ReadOnlySpan<byte> b)
    {
        if (b.Length < 30) return null;
        if (!Tag(b, 0, "RIFF") || !Tag(b, 8, "WEBP")) return null;
        // The RIFF size covers everything after its own 8 bytes; a mismatch means
        // a truncated or padded upload.
        if ((long)BinaryPrimitives.ReadUInt32LittleEndian(b[4..]) + 8 != b.Length) return null;
        if (Tag(b, 12, "VP8X"))
            return (1 + (int)(BinaryPrimitives.ReadUInt32LittleEndian(b[24..]) & 0xffffff),
                1 + (int)(BinaryPrimitives.ReadUInt32LittleEndian(b[27..]) & 0xffffff));
        if (Tag(b, 12, "VP8 "))
        {
            // Key frame start code, then 14-bit width and height.
            if (b[23] != 0x9d || b[24] != 0x01 || b[25] != 0x2a) return null;
            return (BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3fff, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3fff);
        }
        if (Tag(b, 12, "VP8L"))
        {
            if (b[20] != 0x2f) return null;
            var bits = BinaryPrimitives.ReadUInt32LittleEndian(b[21..]);
            return ((int)(bits & 0x3fff) + 1, (int)((bits >> 14) & 0x3fff) + 1);
        }
        return null;
    }

    /// <summary>VP8X flag bits for the chunks StripMetadata drops.</summary>
    private const byte ExifFlag = 0x08;
    private const byte XmpFlag = 0x04;

    /// <summary>
    /// The same WebP without its EXIF and XMP chunks (location, camera), or null
    /// when the chunks do not add up. Photos lose their metadata here at the latest.
    /// </summary>
    public static byte[]? StripMetadata(byte[] bytes)
    {
        var kept = new List<(int At, int Length)>();
        var dropped = false;
        for (var at = 12; at < bytes.Length;)
        {
            if (at + 8 > bytes.Length) return null;
            var size = (long)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
            var end = at + 8 + size + (size % 2);
            if (end > bytes.Length) return null;
            if (Tag(bytes, at, "EXIF") || Tag(bytes, at, "XMP ")) dropped = true;
            else kept.Add((at, (int)(end - at)));
            at = (int)end;
        }
        if (!dropped) return bytes;

        var body = kept.Sum(c => c.Length);
        var output = new byte[12 + body];
        bytes.AsSpan(0, 12).CopyTo(output);
        BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(4), (uint)(4 + body));
        var to = 12;
        foreach (var (from, length) in kept)
        {
            bytes.AsSpan(from, length).CopyTo(output.AsSpan(to));
            to += length;
        }
        if (Tag(bytes, 12, "VP8X")) output[20] &= unchecked((byte)~(ExifFlag | XmpFlag));
        return output;
    }
}
