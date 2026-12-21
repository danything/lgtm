namespace Lgtm.Tests;

[TestClass]
public sealed class TagsTests(TestContext testContext)
{
    private static string Lists(List<List<string>> l) => string.Join("|", l.Select(x => string.Join(",", x)));

    [TestMethod]
    public void EveryTagIsWrittenOnce()
    {
        var firsts = Tags.Words.Select(w => w[0]).ToList();
        Assert.HasCount(firsts.Count, firsts.Distinct());
    }

    [TestMethod]
    public void KanaWidthAndCaseFoldTogether()
    {
        Assert.AreEqual(Tags.Fold("ねこ"), Tags.Fold("ネコ"));
        Assert.AreEqual(Tags.Fold("ねこ"), Tags.Fold("ﾈｺ"));
        Assert.AreEqual("pc", Tags.Fold(" ＰＣ "));
        // The sound marks join the kana before them, as NFKC does.
        Assert.AreEqual("がんだむ ぱん ゔぁ", Tags.Fold("ｶﾞﾝﾀﾞﾑ\u3000ﾊﾟﾝ ｳﾞｧ"));
    }

    [TestMethod]
    [DataRow("ねこ", "猫")]
    [DataRow("ネコ", "猫")]
    [DataRow("cat", "猫")]
    [DataRow("泣いてる", "泣く")]
    [DataRow("ラーメ", "ラーメン")]
    [DataRow("ピース", "ピース")]
    [DataRow("海老", "")]
    [DataRow("猫  夜景", "猫|夜景")]
    [DataRow("  ", "")]
    public void WhichTagsASearchMeans(string q, string tags) => Assert.AreEqual(tags, Lists(Tags.For(q)));

    [TestMethod]
    public void TagsInsideTheWords()
    {
        var found = Tags.For("笑顔でピース")[0];
        Assert.Contains("笑顔", found);
        Assert.Contains("ピース", found);
    }

    [TestMethod]
    public void APictureOfATagGetsItFirst()
    {
        foreach (var word in new[] { "猫", "ラーメン", "夜景", "ギター" })
            Assert.AreEqual(word, Tags.Pick(Tags.VectorOf(word), null)[0].Word);
    }

    [TestMethod]
    public void AStrictTagNeedsThePictureToStandFarOutFromTheRest()
    {
        var shiba = Tags.VectorOf("柴犬");
        // Without stats there is nothing to stand out from.
        Assert.DoesNotContain("柴犬", Tags.Pick(shiba, null).Select(t => t.Word).ToList());
        var stats = new Tags.StatsBuilder();
        foreach (var word in new[] { "ラーメン", "夜景", "ギター", "ピース", "海" }) stats.Add(Tags.Cosines(Tags.VectorOf(word)));
        Assert.AreEqual("柴犬", Tags.Pick(shiba, stats.Done())[0].Word);
    }

    /// <summary>Uploads one picture per word, each its own size, tagged as that word.</summary>
    private static async Task<List<string>> Upload(Scratch s, params string[] words)
    {
        var calls = 0;
        s.Grouping.Embedder = _ => Tags.VectorOf(words[calls++]);
        var names = await s.Create("u1", [.. words.Select((_, i) => (i + 1, 1))]);
        await s.Grouping.GroupLater(names);
        return names;
    }

    private static List<string> Search(Scratch s, string q, string? group = null) =>
        [.. s.Images.Get(0, 10, false, null, null, new TopFilter(group, null, q)).Select(i => i.Name)];

    [TestMethod]
    public async Task FindsPicturesByTheirTagsInAnySpelling()
    {
        using var s = new Scratch();
        var names = await Upload(s, "ラーメン", "猫", "夜景");
        Assert.AreSequenceEqual(new[] { names[0] }, Search(s, "ラーメン"));
        Assert.AreSequenceEqual(new[] { names[1] }, Search(s, "ねこ"));
        Assert.AreSequenceEqual(new[] { names[2] }, Search(s, "夜景"));
        Assert.IsEmpty(Search(s, "ラーメン 猫"));
        Assert.IsEmpty(Search(s, "見たことのない言葉"));
    }

    [TestMethod]
    public async Task NarrowsByGroupAndCountsWhatItFoundPerGroup()
    {
        using var s = new Scratch();
        var names = await Upload(s, "ラーメン", "猫");
        Assert.AreSequenceEqual(new[] { names[0] }, Search(s, "ラーメン", "food"));
        Assert.AreEqual("food:1", string.Join(",", s.Images.GroupSections("ラーメン").Select(x => $"{x.Key}:{x.Count}")));
        Assert.IsEmpty(s.Images.GroupSections("見たことのない言葉"));
    }

    [TestMethod]
    public async Task TagsComeBackFromTheStoredEmbeddingsAtAStart()
    {
        using var s = new Scratch();
        await Upload(s, "ラーメン", "猫");
        s.Exec("DELETE FROM lImageTag");
        Assert.IsEmpty(Search(s, "ラーメン"));
        s.Grouping.Embedder = _ => throw new InvalidOperationException("not called");
        await s.Grouping.Start();
        Assert.HasCount(1, Search(s, "ラーメン"));
        var popular = s.Images.PopularTags(20);
        Assert.Contains("ラーメン", popular);
        Assert.Contains("猫", popular);
    }

    [TestMethod]
    public async Task APictureDeletedWhileAStartRetagsGetsNoTagsBack()
    {
        using var s = new Scratch();
        for (var i = 0; i < 6; i++)
        {
            s.Exec("DELETE FROM lImage");
            var names = await Upload(s, "ラーメン", "猫");
            s.Grouping.Embedder = _ => throw new InvalidOperationException("not called");
            var start = Task.Run(s.Grouping.Start, testContext.CancellationToken);
            await Task.Delay(i, testContext.CancellationToken);
            Assert.IsTrue(s.Images.Delete(names[0], "u1"));
            await start;
        }
        Assert.AreEqual(0L, s.Long("SELECT COUNT(*) FROM lImageTag WHERE imageId NOT IN (SELECT id FROM lImage)"));
    }

    [TestMethod]
    public async Task ADeletedPictureTakesItsTagsWithIt()
    {
        using var s = new Scratch();
        var names = await Upload(s, "ラーメン");
        Assert.IsTrue(s.Images.Delete(names[0], "u1"));
        Assert.AreEqual(0L, s.Long("SELECT COUNT(*) FROM lImageTag"));
    }

    [TestMethod]
    public async Task APreviewGetsItsPictureTagsBestFirst()
    {
        using var s = new Scratch();
        var names = await Upload(s, "ラーメン", "猫");
        Assert.AreEqual("ラーメン", s.Images.TagsOf(names[0])[0]);
        Assert.AreEqual("猫", s.Images.TagsOf(names[1])[0]);
        Assert.DoesNotContain("猫", s.Images.TagsOf(names[0]));
        Assert.IsEmpty(s.Images.TagsOf("no-such.webp"));
    }
}
