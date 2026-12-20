namespace Lgtm.Tests;

[TestClass]
public sealed class PixelsTests
{
    // A 4×2 mark, opaque on its left half only.
    private static readonly Rgba Mark = new([.. Enumerable.Range(0, 4 * 2 * 4).Select(i => (byte)(i % 4 == 3 && i / 4 % 4 < 2 ? 255 : 0))], 4, 2);

    [TestMethod]
    public void TheMaskSitsWhereTheStamperPutsTheMark()
    {
        // 8×8 picture: the mark is scaled ×2 to 8×4 and centred, rows 2..5.
        var mask = Pixels.MarkMask(Mark, 8, 8);
        string Row(int y) => string.Concat(mask.AsSpan(y * 8, 8).ToArray());
        Assert.AreEqual("00000000", Row(1));
        Assert.AreEqual("11110000", Row(2));
        Assert.AreEqual("11110000", Row(5));
        Assert.AreEqual("00000000", Row(6));
    }

    [TestMethod]
    public void UnknownPixelsTakeTheirNeighboursColour()
    {
        var rgb = Enumerable.Repeat(200f, 4 * 4 * 3).ToArray();
        var known = Enumerable.Repeat((byte)1, 16).ToArray();
        known[5] = 0;
        Array.Fill(rgb, 0f, 15, 3);
        Pixels.Fill(rgb, known, 4);
        Assert.AreEqual(200f, rgb[15], 0.01f);
    }

    [TestMethod]
    public void APictureUnderAMarkComesOutAsIfTheMarkWereNotThere()
    {
        var red = new Rgba([.. Enumerable.Range(0, 64 * 64 * 4).Select(i => (byte)(i % 4 is 0 or 3 ? 255 : 0))], 64, 64);
        var output = Pixels.ModelInput(red, Mark);
        Assert.HasCount(3 * Pixels.Size * Pixels.Size, output);
        // Every pixel, masked or not, is the same red.
        Assert.HasCount(1, output.Take(Pixels.Size * Pixels.Size).Distinct());
    }
}
