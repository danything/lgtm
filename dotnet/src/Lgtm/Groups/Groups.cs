using System.Text.Json;

namespace Lgtm.Groups;

/// <summary>The top page's groups and 人's scenes, in the order the page lists them.</summary>
internal static class Kinds
{
    public static readonly (string Key, string Label)[] Groups =
    [
        ("person", "人"),
        ("food", "食べ物"),
        ("anime", "アニメ・イラスト"),
        ("screen", "画面・文字"),
        ("cat", "猫"),
        ("dog", "犬"),
        ("animal", "動物"),
        ("other", "その他"),
    ];

    /// <summary>人, split by what is going on; most-common first.</summary>
    public static readonly (string Key, string Label)[] Scenes =
    [
        ("selfie", "顔のアップ"),
        ("group", "ふたり・みんな"),
        ("outfit", "全身・衣装"),
        ("live", "ライブ・ステージ"),
        ("drink", "飲み物・食べ物と"),
        ("pose", "ポーズ"),
        ("rest", "そのほか"),
    ];

    public static bool IsGroup(string? key) => Groups.Any(g => g.Key == key);
    public static bool IsScene(string? key) => Scenes.Any(s => s.Key == key);
    public static string GroupLabel(string key) => Groups.First(g => g.Key == key).Label;
}

/// <summary>
/// Picks the group and the scene from an embedding: the prompts' centroids
/// (scripts/centroids.ts put them through CLIP's text tower) closest to it.
/// </summary>
internal static class Classify
{
    // Animal ears and plush toys scored as 猫 by a hair; the animals have to win
    // clearly (on the 1,668 pictures then, 猫 went from 24 to 8, nearly all real).
    private const double AnimalHandicap = 0.01;
    private static readonly string[] Animals = ["cat", "dog", "animal"];

    private static readonly (string Key, double[] C)[] GroupCentroids = Centroids("centroids.json");

    // "rest/outdoor" and the like each keep their own prompt but share そのほか.
    private static readonly (string Key, double[] C)[] SceneCentroids =
        [.. Centroids("scene-centroids.json").Select(c => (c.Key.Split('/')[0], c.C))];

    /// <summary>
    /// The same shot uploaded again (or one a moment apart). On the 1,668 pictures
    /// every pair at 0.97 looked the same; below it, poses and outfits differ.
    /// Keys stay once given, so changing this needs a migration clearing dupKey.
    /// </summary>
    public const double SameShot = 0.97;

    /// <summary>The group, and the scene when it is 人.</summary>
    public static (string Group, string? Scene) Of(ReadOnlySpan<float> e)
    {
        var group = Best(GroupCentroids, e, "other", true);
        return (group, group == "person" ? Best(SceneCentroids, e, "rest", false) : null);
    }

    private static string Best((string Key, double[] C)[] centroids, ReadOnlySpan<float> e, string fallback, bool handicap)
    {
        var best = fallback;
        var bestScore = double.NegativeInfinity;
        foreach (var (key, c) in centroids)
        {
            double s = 0;
            for (var i = 0; i < c.Length; i++) s += c[i] * e[i];
            if (handicap && Animals.Contains(key)) s -= AnimalHandicap;
            if (s > bestScore)
            {
                bestScore = s;
                best = key;
            }
        }
        return best;
    }

    private static (string Key, double[] C)[] Centroids(string name)
    {
        using var doc = JsonDocument.Parse(Resources.Read(name));
        return [.. doc.RootElement.EnumerateObject().Select(p => (p.Name, p.Value.EnumerateArray().Select(x => x.GetDouble()).ToArray()))];
    }
}

internal static class Resources
{
    /// <summary>A file embedded from the repository (the csproj names them).</summary>
    public static byte[] Read(string name)
    {
        using var s = typeof(Resources).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"{name} is not embedded");
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }
}
