namespace Lgtm.Groups;

internal static class Score
{
    /// <summary>v scaled to length 1 (sums in double, as the Bun version).</summary>
    public static float[] Unit(ReadOnlySpan<float> v)
    {
        double n = 0;
        foreach (var x in v) n += (double)x * x;
        n = Math.Sqrt(n);
        if (n == 0) n = 1;
        var output = new float[v.Length];
        for (var i = 0; i < v.Length; i++) output[i] = (float)(v[i] / n);
        return output;
    }

    /// <summary>Frames of one animation, as one picture.</summary>
    public static float[] MeanOf(IEnumerable<float[]> embeddings)
    {
        var sum = new float[Clip.Dims];
        foreach (var e in embeddings)
            for (var i = 0; i < sum.Length; i++) sum[i] += e[i];
        return Unit(sum);
    }

    public static double Cosine(ReadOnlySpan<float> a, ReadOnlySpan<float> b)
    {
        double s = 0;
        for (var i = 0; i < a.Length; i++) s += (double)a[i] * b[i];
        return s;
    }
}
