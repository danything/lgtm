using Microsoft.ML.OnnxRuntime;

namespace Lgtm.Groups;

/// <summary>The model could not be loaded: grouping stops instead of retrying every picture.</summary>
internal sealed class ModelUnavailableException(string message, Exception inner) : Exception(message, inner);

/// <summary>
/// A picture's embedding from CLIP ViT-B/32's image tower (MIT), quantised to 8
/// bits. The Dockerfile fetches the file at this revision; stored embeddings
/// only mean anything with it. <c>dir</c> holds vision.onnx.
/// </summary>
internal sealed class Clip : IDisposable
{
    public const string Repo = "Xenova/clip-vit-base-patch32";
    public const string Revision = "6b7c523703ae26e39be4b03774966f8571c7f523";
    public const int Dims = 512;

    /// <summary>An animation is judged by this many frames, spread over it.</summary>
    private const int FrameCount = 3;

    private static readonly long[] Shape = [1, 3, Pixels.Size, Pixels.Size];

    private readonly InferenceSession session;
    private readonly RunOptions run = new();
    private readonly Rgba mark;

    private Clip(InferenceSession session, Rgba mark)
    {
        this.session = session;
        this.mark = mark;
    }

    // onnxruntime reports usage to Microsoft unless told not to (the image also sets
    // ORT_DISABLE_TELEMETRY); errors only in the log. Made once per process.
    private static readonly Lazy<OrtEnv> Env = new(() =>
    {
        var options = new EnvironmentCreationOptions { logLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
        var env = OrtEnv.CreateInstanceWithOptions(ref options);
        env.DisableTelemetryEvents();
        return env;
    });

    /// <summary>Reads the model once; <paramref name="markWebp"/> is the LGTM mark the stamper puts on.</summary>
    public static Clip Load(string dir, ReadOnlySpan<byte> markWebp)
    {
        try
        {
            var mark = WebP.Frames(markWebp, 1)[0];
            _ = Env.Value;
            // One thread: grouping waits, page requests should not.
            using var options = new Microsoft.ML.OnnxRuntime.SessionOptions { IntraOpNumThreads = 1, InterOpNumThreads = 1 };
            return new Clip(new InferenceSession(Path.Combine(dir, "vision.onnx"), options), mark);
        }
        catch (Exception e)
        {
            throw new ModelUnavailableException(e.Message, e);
        }
    }

    /// <summary>The picture's unit-length embedding, frames averaged.</summary>
    public float[] Embed(ReadOnlySpan<byte> webp)
    {
        var embeddings = new List<float[]>();
        foreach (var picture in WebP.Frames(webp, FrameCount))
        {
            using var input = OrtValue.CreateTensorValueFromMemory(Pixels.ModelInput(picture, mark), Shape);
            using var outputs = session.Run(run, ["pixel_values"], [input], ["image_embeds"]);
            embeddings.Add(Score.Unit(outputs[0].GetTensorDataAsSpan<float>()));
        }
        return Score.MeanOf(embeddings);
    }

    public void Dispose()
    {
        run.Dispose();
        session.Dispose();
    }
}
