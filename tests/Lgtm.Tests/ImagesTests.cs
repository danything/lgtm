namespace Lgtm.Tests;

[TestClass]
public sealed class ImagesTests(TestContext testContext)
{
    [TestMethod]
    public async Task StoresEachFileAndAnswersWithTheNamesInOrder()
    {
        using var s = new Scratch();
        var names = await s.Create("u1", (10, 20), (30, 40));
        Assert.HasCount(2, names);
        foreach (var n in names) Assert.IsTrue(File.Exists(s.Images.PathOf(n)));
        Assert.AreSequenceEqual(Enumerable.Reverse(names).ToList(), s.Images.Get(0, 10, true, "u1").Select(i => i.Name).ToList());
    }

    [TestMethod]
    public async Task FileOfServesOnlyStoredNamesInsideTheFolder()
    {
        using var s = new Scratch();
        var name = (await s.Create("u1", (10, 20)))[0];
        File.WriteAllText(Path.Combine(s.Dir, "secret.txt"), "x");
        Assert.AreEqual(Path.GetFullPath(s.Images.PathOf(name)), s.Images.FileOf(name));
        foreach (var bad in new[] { "../secret.txt", "..", "", "missing.webp", Path.Combine(s.Dir, "secret.txt"), "a/" + name, "a\0b" })
            Assert.IsNull(s.Images.FileOf(bad), bad);
    }

    [TestMethod]
    public async Task RecordsTheSize()
    {
        using var s = new Scratch();
        await s.Create("u1", (10, 20));
        var image = s.Images.Get(0, 10, false, "u1")[0];
        Assert.AreEqual((10L, 20L), (image.Width, image.Height));
    }

    [TestMethod]
    public async Task RejectsTheWholeBatchWhenOneFileIsBad()
    {
        using var s = new Scratch();
        var e = await Assert.ThrowsExactlyAsync<HttpError>(() => s.Images.Create([Scratch.File(Scratch.Webp(10, 10)), Scratch.File(new byte[40])], "u1", null));
        Assert.AreEqual(415, e.Status);
        Assert.IsEmpty(s.Images.Get(0, 10, false, null));
    }

    [TestMethod]
    public async Task RejectsMoreThan960PxOnASide()
    {
        using var s = new Scratch();
        var e = await Assert.ThrowsExactlyAsync<HttpError>(() => s.Create("u1", (961, 10)));
        Assert.AreEqual(422, e.Status);
    }

    [TestMethod]
    public async Task NewestFirstPagedByPositionOwnerMarkedDeletable()
    {
        using var s = new Scratch();
        var a = await s.Create("u1", (1, 1));
        await Task.Delay(2, testContext.CancellationToken);
        var b = await s.Create("u2", (1, 1));
        var all = s.Images.Get(0, 10, false, "u1");
        Assert.AreSequenceEqual(b.Concat(a).ToList(), all.Select(i => i.Name).ToList());
        Assert.AreSequenceEqual(new[] { false, true }, all.Select(i => i.IsDeletable).ToArray());
        Assert.AreSequenceEqual(a, s.Images.Get(1, 1, false, null).Select(i => i.Name).ToList());
        Assert.AreSequenceEqual(b, s.Images.Get(0, 10, true, "u2").Select(i => i.Name).ToList());
    }

    [TestMethod]
    public async Task FallsBackToASquareForRowsWithoutASize()
    {
        using var s = new Scratch();
        await s.Create("u1", (5, 5));
        s.Exec("UPDATE lImage SET width = NULL, height = NULL");
        Assert.AreEqual(960L, s.Images.Get(0, 1, false, null)[0].Width);
    }

    [TestMethod]
    public async Task OnlyTheOwnerCanDeleteAndTheFileGoesToo()
    {
        using var s = new Scratch();
        var name = (await s.Create("u1", (1, 1)))[0];
        Assert.IsFalse(s.Images.Delete(name, "u2"));
        Assert.IsTrue(s.Images.Delete(name, "u1"));
        Assert.IsFalse(File.Exists(s.Images.PathOf(name)));
    }

    [TestMethod]
    public async Task DeleteAllRemovesOneOwnersImages()
    {
        using var s = new Scratch();
        await s.Create("u1", (1, 1), (1, 1));
        await s.Create("u2", (1, 1));
        using (var c = s.Db.Open()) Assert.AreEqual(2, s.Images.DeleteAll(c, "u1"));
        Assert.HasCount(1, s.Images.Get(0, 10, false, null));
    }

    [TestMethod]
    public void BackfillReadsSizesOffDisk()
    {
        using var s = new Scratch();
        File.WriteAllBytes(s.Images.PathOf("old.webp"), Scratch.Webp(7, 9));
        s.Exec("INSERT INTO lImage (fileName, userKey, createdAt) VALUES ('old.webp', 'u1', 0)");
        s.Images.BackfillSizes();
        var image = s.Images.Get(0, 1, false, null)[0];
        Assert.AreEqual((7L, 9L), (image.Width, image.Height));
    }

    [TestMethod]
    public void ParsesFoldersAsTheBrowserSendsThem()
    {
        Assert.AreEqual(new FolderFilter(null, true), FolderFilter.Parse("none"));
        Assert.AreEqual(new FolderFilter(3, false), FolderFilter.Parse("3"));
        Assert.IsNull(FolderFilter.Parse("0"));
        Assert.IsNull(FolderFilter.Parse("1.5"));
        Assert.IsNull(FolderFilter.Parse("x"));
        Assert.IsNull(FolderFilter.Parse(null));
    }
}
