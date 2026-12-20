namespace Lgtm.Groups;

/// <summary>
/// The model's input from a stamped picture. The LGTM mark is painted out first:
/// left in, it pulled most photos into 画面・文字 (49% right against 87%).
/// Sums are in double and stored as float, as the Bun version did, so the
/// input is the same to the bit.
/// </summary>
internal static class Pixels
{
    public const int Size = 224;
    private static readonly double[] Mean = [0.48145466, 0.4578275, 0.40821073];
    private static readonly double[] Std = [0.26862954, 0.26130258, 0.27577711];

    /// <summary>1 where the mark lies on a w×h picture, placed as the stamper places it.</summary>
    public static byte[] MarkMask(Rgba mark, int w, int h)
    {
        var k = Math.Min((double)w / mark.Width, (double)h / mark.Height);
        var x0 = (w - mark.Width * k) / 2;
        var y0 = (h - mark.Height * k) / 2;
        var mask = new byte[w * h];
        for (var y = 0; y < h; y++)
        {
            var my = Math.Floor((y + 0.5 - y0) / k);
            if (my < 0 || my >= mark.Height) continue;
            for (var x = 0; x < w; x++)
            {
                var mx = Math.Floor((x + 0.5 - x0) / k);
                if (mx < 0 || mx >= mark.Width) continue;
                if (mark.Data[((int)my * mark.Width + (int)mx) * 4 + 3] > 8) mask[y * w + x] = 1;
            }
        }
        return mask;
    }

    /// <summary>
    /// Area-averages the middle square to Size×Size, skipping masked pixels. A cell
    /// mostly under the mark comes out unknown (0 in known).
    /// </summary>
    public static (float[] Rgb, byte[] Known) Shrink(Rgba picture, byte[] mask)
    {
        var (data, w, h) = (picture.Data, picture.Width, picture.Height);
        var side = Math.Min(w, h);
        var sx = (w - side) / 2;
        var sy = (h - side) / 2;
        var rgb = new float[Size * Size * 3];
        var known = new byte[Size * Size];
        int Edge(int i) => (int)((long)i * side / Size);
        for (var ty = 0; ty < Size; ty++)
        {
            var ya = sy + Edge(ty);
            var yb = Math.Max(ya + 1, sy + Edge(ty + 1));
            for (var tx = 0; tx < Size; tx++)
            {
                var xa = sx + Edge(tx);
                var xb = Math.Max(xa + 1, sx + Edge(tx + 1));
                long r = 0, g = 0, b = 0;
                var n = 0;
                for (var y = ya; y < yb; y++)
                    for (var x = xa; x < xb; x++)
                    {
                        if (mask[y * w + x] != 0) continue;
                        var p = (y * w + x) * 4;
                        r += data[p];
                        g += data[p + 1];
                        b += data[p + 2];
                        n++;
                    }
                if (n * 2 < (yb - ya) * (xb - xa)) continue;
                var t = ty * Size + tx;
                rgb[t * 3] = (float)((double)r / n);
                rgb[t * 3 + 1] = (float)((double)g / n);
                rgb[t * 3 + 2] = (float)((double)b / n);
                known[t] = 1;
            }
        }
        return (rgb, known);
    }

    /// <summary>Fills unknown pixels from coarser averages of the known ones (push-pull).</summary>
    public static void Fill(float[] rgb, byte[] known, int size)
    {
        if (size <= 1) return;
        var half = (size + 1) / 2;
        var coarse = new float[half * half * 3];
        var coarseKnown = new byte[half * half];
        Span<double> sum = stackalloc double[3];
        for (var y = 0; y < half; y++)
            for (var x = 0; x < half; x++)
            {
                sum.Clear();
                var n = 0;
                for (var dy = 0; dy < 2; dy++)
                    for (var dx = 0; dx < 2; dx++)
                    {
                        var yy = y * 2 + dy;
                        var xx = x * 2 + dx;
                        var t = yy * size + xx;
                        if (yy >= size || xx >= size || known[t] == 0) continue;
                        for (var c = 0; c < 3; c++) sum[c] += rgb[t * 3 + c];
                        n++;
                    }
                if (n == 0) continue;
                var to = y * half + x;
                for (var c = 0; c < 3; c++) coarse[to * 3 + c] = (float)(sum[c] / n);
                coarseKnown[to] = 1;
            }
        Fill(coarse, coarseKnown, half);
        for (var y = 0; y < size; y++)
            for (var x = 0; x < size; x++)
            {
                var t = y * size + x;
                if (known[t] != 0) continue;
                var from = (y >> 1) * half + (x >> 1);
                for (var c = 0; c < 3; c++) rgb[t * 3 + c] = coarse[from * 3 + c];
            }
    }

    /// <summary>CHW floats, normalised as CLIP was trained.</summary>
    public static float[] ModelInput(Rgba picture, Rgba mark)
    {
        var (rgb, known) = Shrink(picture, MarkMask(mark, picture.Width, picture.Height));
        Fill(rgb, known, Size);
        const int plane = Size * Size;
        var output = new float[3 * plane];
        for (var i = 0; i < plane; i++)
            for (var c = 0; c < 3; c++)
                output[c * plane + i] = (float)((rgb[i * 3 + c] / 255.0 - Mean[c]) / Std[c]);
        return output;
    }
}
