using System.Text;
using System.Text.Json;

namespace Lgtm.Groups;

/// <summary>How each tag scores across the pictures there are.</summary>
internal sealed record TagStats(float[] Mean, float[] Sd);

internal readonly record struct Tag(string Word, double Score);

/// <summary>
/// Search words for a picture, from the embedding grouping already stored: no
/// model runs for this, and none runs when someone searches. Each tag's prompts
/// were put through CLIP's text tower beforehand (scripts/tags.ts), as the
/// groups' were; a picture gets the tags that stand out for it.
/// </summary>
internal static class Tags
{
    /// <summary>Each tag's words: the one shown first, then other ways to write it.</summary>
    public static readonly string[][] Words;

    // Tags CLIP sees in people too often (scripts/tag-vocabulary.ts): only the
    // far-above rule puts them on.
    private static readonly HashSet<int> Strict;
    private static readonly float[] Vectors;
    private static readonly string[][] Folded;
    private static int Count => Words.Length;

    static Tags()
    {
        using var doc = JsonDocument.Parse(Resources.Read("tags.json"));
        var root = doc.RootElement;
        Words = [.. root.GetProperty("words").EnumerateArray().Select(w => w.EnumerateArray().Select(x => x.GetString()!).ToArray())];
        Strict = [.. root.GetProperty("strict").EnumerateArray().Select(x => x.GetInt32())];
        var q = Convert.FromBase64String(root.GetProperty("vectors").GetString()!);
        var scales = root.GetProperty("scales").EnumerateArray().Select(x => x.GetDouble()).ToArray();
        Vectors = new float[Count * Clip.Dims];
        for (var t = 0; t < Count; t++)
            for (var i = 0; i < Clip.Dims; i++)
                Vectors[t * Clip.Dims + i] = (float)((sbyte)q[t * Clip.Dims + i] * scales[t]);
        Folded = [.. Words.Select(ws => ws.Select(Fold).ToArray())];
    }

    /// <summary>Each tag's cosine to the picture.</summary>
    public static float[] Cosines(ReadOnlySpan<float> e)
    {
        var output = new float[Count];
        for (var t = 0; t < Count; t++)
        {
            double s = 0;
            var v = Vectors.AsSpan(t * Clip.Dims, Clip.Dims);
            for (var i = 0; i < Clip.Dims; i++) s += (double)v[i] * e[i];
            output[t] = (float)s;
        }
        return output;
    }

    /// <summary>Sums Cosines() picture by picture, so they need not all be kept.</summary>
    public sealed class StatsBuilder
    {
        private int n;
        private readonly double[] sum = new double[Count];
        private readonly double[] sq = new double[Count];

        public void Add(float[] c)
        {
            n++;
            for (var t = 0; t < Count; t++)
            {
                sum[t] += c[t];
                sq[t] += (double)c[t] * c[t];
            }
        }

        /// <summary>Null below two pictures, where there is no spread to measure.</summary>
        public TagStats? Done()
        {
            if (n < 2) return null;
            var mean = new float[Count];
            var sd = new float[Count];
            for (var t = 0; t < Count; t++)
            {
                mean[t] = (float)(sum[t] / n);
                var d = Math.Sqrt(Math.Max(sq[t] / n - (double)mean[t] * mean[t], 0));
                sd[t] = (float)(d == 0 || double.IsNaN(d) ? 1 : d);
            }
            return new TagStats(mean, sd);
        }
    }

    // CLIP's logit scale: the softmax over every tag says which fit best.
    private const double LogitScale = 100;
    // A tag goes on when it is among the best for the picture and above its usual
    // score, or far above its usual score though another tag fits better. The
    // strict ones only the latter. Chosen by eye on the 1,650 pictures of 2026-11
    // (docs/model-comparison.md).
    private const double Share = 0.02;
    private const double Above = 1;
    private const double ShareWeak = 0.002;
    private const double FarAbove = 2.5;
    private const int MaxTags = 8;

    /// <summary>
    /// The picture's tags, best first. The score is the tag's share of the
    /// softmax, which search ranks by. Without stats (too few pictures yet) only
    /// the share counts.
    /// </summary>
    public static List<Tag> Pick(ReadOnlySpan<float> e, TagStats? stats)
    {
        var c = Cosines(e);
        var max = float.NegativeInfinity;
        foreach (var x in c) max = Math.Max(max, x);
        var exp = new float[Count];
        double total = 0;
        for (var t = 0; t < Count; t++)
        {
            exp[t] = (float)Math.Exp(LogitScale * ((double)c[t] - max));
            total += exp[t];
        }
        var output = new List<Tag>();
        for (var t = 0; t < Count; t++)
        {
            var share = exp[t] / total;
            var above = stats is null ? Above : ((double)c[t] - stats.Mean[t]) / stats.Sd[t];
            if ((!Strict.Contains(t) && share >= Share && above >= Above) || (share >= ShareWeak && above >= FarAbove))
                output.Add(new Tag(Words[t][0], share));
        }
        // Stable, as Array.prototype.sort: equal scores keep the vocabulary's order.
        return [.. output.OrderByDescending(x => x.Score).Take(MaxTags)];
    }

    /// <summary>
    /// Width and case folded, katakana as hiragana: ネコ, ねこ and ﾈｺ are one.
    /// The width part of NFKC by hand (full-width ASCII, the ideographic space,
    /// half-width kana with their sound marks): the image has no ICU, without
    /// which .NET does not normalize.
    /// </summary>
    public static string Fold(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            var ch = c switch
            {
                >= '\uFF01' and <= '\uFF5E' => (char)(c - 0xFEE0),
                '\u3000' => ' ',
                >= '\uFF61' and <= '\uFF9F' => HalfKana[c - 0xFF61],
                _ => c,
            };
            // A half-width sound mark joins the kana before it, as NFKC composes them.
            if (ch is '\u3099' or '\u309A' && b.Length > 0 && Voiced(b[^1], ch) is { } joined) b[^1] = joined;
            else b.Append(ch);
        }
        var lower = b.ToString().ToLowerInvariant();
        b.Clear();
        foreach (var ch in lower) b.Append(ch is >= 'ァ' and <= 'ヶ' ? (char)(ch - 0x60) : ch);
        return b.ToString().Trim();
    }

    // U+FF61..U+FF9F as NFKC maps them; ﾞ and ﾟ become the combining marks.
    private const string HalfKana = "。「」、・ヲァィゥェォャュョッーアイウエオカキクケコサシスセソタチツテトナニヌネノハヒフヘホマミムメモヤユヨラリルレロワン\u3099\u309A";

    private static char? Voiced(char kana, char mark) => (kana, mark) switch
    {
        ('ウ', '\u3099') => 'ヴ',
        ('ワ', '\u3099') => 'ヷ',
        ('ヲ', '\u3099') => 'ヺ',
        (_, '\u3099') when "カキクケコサシスセソタチツテトハヒフヘホ".Contains(kana) => (char)(kana + 1),
        (_, '\u309A') when "ハヒフヘホ".Contains(kana) => (char)(kana + 2),
        _ => null,
    };

    /// <summary>
    /// The tags a search means, one list per word of it (split on spaces); a
    /// picture has to have a tag from every list. A word finds a tag that is
    /// written that way, that starts with it (ラー finds ラーメン), or that it
    /// contains (笑顔でピース finds 笑顔 and ピース). A single letter or kana only finds
    /// its own tag, so 海 does not come up for 海老. A word that finds nothing
    /// gives an empty list: nothing matches. A word that is a tag finds only
    /// that tag (ねこ is 猫, not ねこみみ too).
    /// </summary>
    public static List<List<string>> For(string query) =>
    [
        .. Fold(query).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Take(5).Select(term =>
        {
            List<string> Where(Func<string, bool> match) =>
                [.. Words.Where((_, t) => Folded[t].Any(match)).Select(w => w[0])];
            var exact = Where(w => w == term);
            return exact.Count > 0
                ? exact
                : Where(w => (term.Length >= 2 && w.StartsWith(term, StringComparison.Ordinal)) || (w.Length >= 2 && term.Contains(w, StringComparison.Ordinal)));
        }),
    ];

    /// <summary>The tag's own direction: a picture that is nothing but it. For tests.</summary>
    public static float[] VectorOf(string word)
    {
        var t = Array.FindIndex(Words, w => w[0] == word);
        if (t < 0) throw new ArgumentException($"{word} is not a tag");
        return Vectors.AsSpan(t * Clip.Dims, Clip.Dims).ToArray();
    }
}
