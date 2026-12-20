using System.Text.Json;

namespace Lgtm.Tests;

[TestClass]
public sealed class GroupingTests(TestContext testContext)
{
    private static readonly Dictionary<string, float[]> Centroids = Read("centroids.json");
    private static readonly Dictionary<string, float[]> SceneCentroids = Read("scene-centroids.json");

    private static Dictionary<string, float[]> Read(string name)
    {
        using var doc = JsonDocument.Parse(Resources.Read(name));
        return doc.RootElement.EnumerateObject().ToDictionary(p => p.Name, p => p.Value.EnumerateArray().Select(x => x.GetSingle()).ToArray());
    }

    private static float[] Vector(string key) => Centroids[key];

    private static string Sections(List<Section> s) => string.Join(",", s.Select(x => $"{x.Key}:{x.Count}"));

    /// <summary>Answers in turn; pictures with one answer and one size count as copies, so tests give each its own size.</summary>
    private static Func<byte[], float[]> Answers(params float[][] answers)
    {
        var calls = 0;
        return _ => answers[calls++];
    }

    [TestMethod]
    public void PicksTheGroupWhosePromptsAreNearest()
    {
        foreach (var key in new[] { "person", "food", "cat" }) Assert.AreEqual(key, Classify.Of(Vector(key)).Group);
    }

    [TestMethod]
    public void PicksTheSceneWhosePromptsAreNearest()
    {
        // A scene centroid on its own is not 人; nudged towards 人 it is.
        string Scene(string key) => Classify.Of(Score.Unit([.. Vector("person").Select((x, i) => x + 0.3f * SceneCentroids[key][i])])).Scene!;
        Assert.AreEqual("live", Scene("live"));
        Assert.AreEqual("selfie", Scene("selfie"));
    }

    [TestMethod]
    public async Task GroupsUploadsThenRegroupsFromWhatItStored()
    {
        using var s = new Scratch();
        s.Grouping.Embedder = Answers(Vector("food"), Vector("person"), Vector("person"));
        await s.Grouping.GroupLater(await s.Create("u1", (1, 1), (2, 1), (3, 1)));
        Assert.AreEqual("person:2,food:1", Sections(s.Images.GroupSections(null)));
        Assert.HasCount(1, s.Images.Get(0, 10, false, null, null, new TopFilter("food")));

        // A start with the stored embeddings needs no model.
        s.Exec("UPDATE lImage SET grp = NULL");
        s.Grouping.Embedder = _ => throw new InvalidOperationException("not called");
        await s.Grouping.Start();
        Assert.AreEqual("person:2,food:1", Sections(s.Images.GroupSections(null)));
    }

    [TestMethod]
    public async Task AStartGroupsThePicturesStoredBeforeGroups()
    {
        using var s = new Scratch();
        s.Grouping.Embedder = _ => Vector("other");
        await s.Create("u1", (1, 1));
        await s.Grouping.Start();
        Assert.AreEqual("other:1", Sections(s.Images.GroupSections(null)));
    }

    [TestMethod]
    public async Task OtherComesLastHoweverBig()
    {
        using var s = new Scratch();
        s.Grouping.Embedder = Answers(Vector("other"), Vector("other"), Vector("cat"));
        await s.Grouping.GroupLater(await s.Create("u1", (1, 1), (2, 1), (3, 1)));
        Assert.AreEqual("cat:1,other:2", Sections(s.Images.GroupSections(null)));
    }

    [TestMethod]
    public async Task APictureQueuedAsTheRunEndsIsNotLeftBehind()
    {
        using var s = new Scratch();
        for (var i = 0; i < 20; i++)
        {
            s.Exec("DELETE FROM lImage");
            var names = await s.Create("u1", (1, 1), (2, 1));
            Task? late = null;
            s.Grouping.Embedder = _ =>
            {
                late ??= Task.Run(() => s.Grouping.GroupLater([names[1]]), testContext.CancellationToken);
                return Vector("food");
            };
            await s.Grouping.GroupLater([names[0]]);
            await late!;
            await s.Grouping.GroupLater([]);
            Assert.AreEqual("food:2", Sections(s.Images.GroupSections(null)));
        }
    }

    [TestMethod]
    public async Task OnePictureFailingDoesNotStopTheRest()
    {
        using var s = new Scratch();
        var calls = 0;
        s.Grouping.Embedder = _ => calls++ == 0 ? throw new InvalidOperationException("broken") : Vector("dog");
        await s.Grouping.GroupLater(await s.Create("u1", (1, 1), (1, 1)));
        Assert.AreEqual("dog:1", Sections(s.Images.GroupSections(null)));
    }

    [TestMethod]
    public async Task AModelThatCannotBeReadStopsGroupingAndSaysSo()
    {
        using var s = new Scratch();
        var names = await s.Create("u1", (1, 1), (2, 1));
        await s.Grouping.GroupLater(names);
        Assert.AreEqual(0L, s.Long("SELECT COUNT(*) FROM lImage WHERE grp IS NOT NULL"));
        Assert.ThrowsExactly<ModelUnavailableException>(() => Clip.Load(s.Settings.ModelDir, Resources.Read("lgtm.webp")));
    }

    [TestMethod]
    public async Task PersonIsSplitByScene()
    {
        using var s = new Scratch();
        float[] PersonIn(string scene) => Score.Unit([.. Vector("person").Select((x, i) => x + 0.3f * SceneCentroids[scene][i])]);
        var live = PersonIn("live");
        var selfie = PersonIn("selfie");
        s.Grouping.Embedder = Answers(live, live, selfie, Vector("food"));
        // Different sizes, so none counts as a copy of another.
        await s.Grouping.GroupLater(await s.Create("u1", (4, 3), (3, 4), (5, 3), (1, 1)));
        Assert.AreEqual("live:2,selfie:1", Sections(s.Images.SceneSections(null)));
        Assert.HasCount(1, s.Images.Get(0, 10, false, null, null, new TopFilter("person", "selfie")));
        Assert.AreEqual(1L, s.Long("SELECT COUNT(*) FROM lImage WHERE grp = 'food' AND scene IS NULL"));
    }

    [TestMethod]
    public async Task TheTopShowsOneCopyOfAShotTheNewestAndTheOwnerSeesAll()
    {
        using var s = new Scratch();
        s.Grouping.Embedder = _ => Vector("food");
        var older = (await s.Create("u1", (4, 3)))[0];
        await Task.Delay(2, testContext.CancellationToken);
        var newer = (await s.Create("u2", (4, 3)))[0];
        // Same picture, other proportions: not a copy.
        var other = (await s.Create("u1", (3, 4)))[0];
        await s.Grouping.GroupLater([older, newer, other]);
        Assert.AreSequenceEqual(new[] { newer, other }.Order().ToArray(), s.Images.Get(0, 10, false, null).Select(i => i.Name).Order().ToArray());
        Assert.AreEqual("food:2", Sections(s.Images.GroupSections(null)));
        Assert.AreSequenceEqual(new[] { older, other }.Order().ToArray(), s.Images.Get(0, 10, true, "u1").Select(i => i.Name).Order().ToArray());

        // Keyed again newest first, the copies still end up together.
        s.Exec("UPDATE lImage SET dupKey = NULL");
        s.Exec("UPDATE lImage SET createdAt = -createdAt WHERE fileName != ?", newer);
        await s.Grouping.Start();
        Assert.HasCount(2, s.Images.Get(0, 10, false, null));
    }

    [TestMethod]
    public async Task APictureWhoseSizeIsNotKnownYetIsNobodysCopy()
    {
        using var s = new Scratch();
        s.Grouping.Embedder = _ => Vector("food");
        var names = await s.Create("u1", (4, 4), (4, 4));
        await s.Grouping.GroupLater(names);
        Assert.HasCount(1, s.Images.Get(0, 10, false, null));
        // Keyed again at a start, with one size lost.
        s.Exec("UPDATE lImage SET dupKey = NULL");
        s.Exec("UPDATE lImage SET width = NULL, height = NULL WHERE fileName = ?", names[0]);
        await s.Grouping.Start();
        Assert.HasCount(2, s.Images.Get(0, 10, false, null));
    }
}
