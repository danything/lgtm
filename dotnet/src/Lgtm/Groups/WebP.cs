using System.Runtime.InteropServices;

namespace Lgtm.Groups;

/// <summary>A decoded frame: RGBA, not premultiplied.</summary>
internal sealed record Rgba(byte[] Data, int Width, int Height);

/// <summary>
/// Stored WebPs read with libwebp's animation decoder, as wasm/lgtm.cpp's
/// WebPDecoder does in the browser. libwebp is linked into the executable
/// (DirectPInvoke); tests load it as libwebp.so.
/// </summary>
internal static unsafe partial class WebP
{
    /// <summary>Up to <paramref name="count"/> frames, evenly spaced, starting with the first.</summary>
    public static List<Rgba> Frames(ReadOnlySpan<byte> webp, int count)
    {
        fixed (byte* bytes = webp)
        {
            var data = new WebPData { Bytes = bytes, Size = (nuint)webp.Length };
            AnimDecoderOptions options;
            if (WebPAnimDecoderOptionsInitInternal(&options, DemuxAbiVersion) == 0)
                throw new InvalidDataException("libwebp does not match");
            options.ColorMode = ModeRgba;
            options.UseThreads = 0;
            var dec = WebPAnimDecoderNewInternal(&data, &options, DemuxAbiVersion);
            if (dec == 0) throw new InvalidDataException("not a WebP");
            try
            {
                AnimInfo info;
                if (WebPAnimDecoderGetInfo(dec, &info) == 0) throw new InvalidDataException("not a WebP");
                int width = (int)info.CanvasWidth, height = (int)info.CanvasHeight;
                var total = Math.Max(1, (int)info.FrameCount);
                var n = Math.Min(count, total);
                var want = new HashSet<int>();
                for (var i = 0; i < n; i++) want.Add((int)Math.Floor((double)i * total / n));
                var last = want.Max();
                var size = width * height * 4;
                var frames = new List<Rgba>();
                for (var i = 0; i <= last && WebPAnimDecoderHasMoreFrames(dec) != 0; i++)
                {
                    byte* buf;
                    int timestamp;
                    if (WebPAnimDecoderGetNext(dec, &buf, &timestamp) == 0) break;
                    if (want.Contains(i)) frames.Add(new Rgba(new ReadOnlySpan<byte>(buf, size).ToArray(), width, height));
                }
                if (frames.Count == 0) throw new InvalidDataException("no frames");
                return frames;
            }
            finally
            {
                WebPAnimDecoderDelete(dec);
            }
        }
    }

    private const string Lib = "webp";
    // WEBP_DEMUX_ABI_VERSION and MODE_RGBA in libwebp 1.6's headers.
    private const int DemuxAbiVersion = 0x0107;
    private const int ModeRgba = 1;

    [StructLayout(LayoutKind.Sequential)]
    private struct WebPData
    {
        public byte* Bytes;
        public nuint Size;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimDecoderOptions
    {
        public int ColorMode;
        public int UseThreads;
        public fixed uint Padding[7];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AnimInfo
    {
        public uint CanvasWidth;
        public uint CanvasHeight;
        public uint LoopCount;
        public uint BgColor;
        public uint FrameCount;
        public fixed uint Padding[4];
    }

    [LibraryImport(Lib)]
    private static partial int WebPAnimDecoderOptionsInitInternal(AnimDecoderOptions* options, int abi);

    [LibraryImport(Lib)]
    private static partial nint WebPAnimDecoderNewInternal(WebPData* data, AnimDecoderOptions* options, int abi);

    [LibraryImport(Lib)]
    private static partial int WebPAnimDecoderGetInfo(nint dec, AnimInfo* info);

    [LibraryImport(Lib)]
    private static partial int WebPAnimDecoderHasMoreFrames(nint dec);

    [LibraryImport(Lib)]
    private static partial int WebPAnimDecoderGetNext(nint dec, byte** buf, int* timestamp);

    [LibraryImport(Lib)]
    private static partial void WebPAnimDecoderDelete(nint dec);
}
