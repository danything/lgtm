using System.Text.Json;

namespace Lgtm.Tests;

/// <summary>
/// The real model, where the Dockerfile's test stage puts it (MODEL_DIR) with
/// libwebp.so. The golden embeddings are what the Bun version stored for the
/// same files. The input is built the same way to the bit, so on one machine they
/// match exactly; another CPU takes other kernels in onnxruntime and may differ
/// in the last bit of a float.
/// </summary>
[TestClass]
public sealed class ClipTests
{
    private static string ModelDir => Environment.GetEnvironmentVariable("MODEL_DIR") ?? "model";

    [TestMethod]
    public void GivesTheEmbeddingsTheBunVersionStored()
    {
        if (!File.Exists(Path.Combine(ModelDir, "vision.onnx"))) Assert.Inconclusive("no model here");
        using var clip = Clip.Load(ModelDir, Resources.Read("lgtm.webp"));
        using var doc = JsonDocument.Parse(File.ReadAllBytes("clip-golden.json"));
        foreach (var picture in doc.RootElement.EnumerateObject())
        {
            var want = picture.Value.EnumerateArray().Select(x => x.GetSingle()).ToArray();
            var got = clip.Embed(File.ReadAllBytes(picture.Name));
            Assert.HasCount(want.Length, got);
            var worst = want.Zip(got, (a, b) => Math.Abs(a - b)).Max();
            Assert.IsLessThanOrEqualTo(1e-6f, worst, picture.Name);
        }
    }

    [TestMethod]
    public void ReadsEveryFrameItWantsOfAnAnimation()
    {
        if (!File.Exists(Path.Combine(ModelDir, "vision.onnx"))) Assert.Inconclusive("no model here");
        var frames = WebP.Frames(File.ReadAllBytes("frames-96x64.webp"), 3);
        Assert.HasCount(3, frames);
        Assert.AreEqual((96, 64), (frames[0].Width, frames[0].Height));
        Assert.AreNotSequenceEqual(frames[0].Data, frames[1].Data);
    }
}
