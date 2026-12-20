using System.Globalization;

namespace Lgtm;

/// <summary>Everything comes from the environment, with the Bun version's names and defaults.</summary>
public sealed record Settings
{
    public string DbPath { get; init; } = "data/lgtm.db";
    public string ImagesDir { get; init; } = "images";
    /// <summary>Holds vision.onnx.</summary>
    public string ModelDir { get; init; } = "model";
    /// <summary>Where favicon.svg, robots.txt and the like are.</summary>
    public string StaticDir { get; init; } = "static";
    /// <summary>The browser's bundled scripts, styles and wasm.</summary>
    public string ClientDir { get; init; } = "client";
    public string Urls { get; init; } = "http://0.0.0.0:3000";
    /// <summary>Headers the proxy in front puts the original scheme and host in (adapter-bun's names).</summary>
    /// <summary>ORIGIN: the site's own address when no proxy header gives it (as adapter-bun).</summary>
    public string? Origin { get; init; }
    public string? ProtocolHeader { get; init; }
    public string? HostHeader { get; init; }
    /// <summary>One upload request (BODY_SIZE_LIMIT; also the browser's limit).</summary>
    public long BodySizeLimit { get; init; } = 100 * 1024 * 1024;
    /// <summary>Requests in flight get this long to finish when the pod is stopped.</summary>
    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(30);
    /// <summary>GitHub logins who can open /admin, and whom it cannot revoke.</summary>
    public string[] AdminLogins { get; init; } = [];
    public string GitHubClientId { get; init; } = "";
    public string GitHubClientSecret { get; init; } = "";
    /// <summary>The commit, so every rollout has its own asset URLs.</summary>
    public string Version { get; init; } = "dev";

    public static Settings FromEnvironment(Func<string, string?> env)
    {
        string? Get(string name) => env(name) is { Length: > 0 } v ? v : null;
        var host = Get("HOST") ?? "0.0.0.0";
        var port = Get("PORT") ?? "3000";
        return new Settings
        {
            DbPath = Get("DB_PATH") ?? "data/lgtm.db",
            ModelDir = Get("MODEL_DIR") ?? "model",
            Urls = $"http://{host}:{port}",
            Origin = Get("ORIGIN")?.TrimEnd('/'),
            ProtocolHeader = Get("PROTOCOL_HEADER"),
            HostHeader = Get("HOST_HEADER"),
            BodySizeLimit = Get("BODY_SIZE_LIMIT") is { } limit ? ParseSize(limit) : 100 * 1024 * 1024,
            ShutdownTimeout = TimeSpan.FromSeconds(Get("SHUTDOWN_TIMEOUT") is { } t ? int.Parse(t, CultureInfo.InvariantCulture) : 30),
            AdminLogins = [.. (Get("ADMIN_GH_LOGINS") ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)],
            GitHubClientId = Get("GITHUB_CLIENT_ID") ?? "",
            GitHubClientSecret = Get("GITHUB_CLIENT_SECRET") ?? "",
            Version = Get("APP_VERSION") ?? "dev",
        };
    }

    /// <summary>adapter-bun's form: bytes, or a number with K, M or G.</summary>
    public static long ParseSize(string value)
    {
        var unit = char.ToUpperInvariant(value[^1]) switch
        {
            'K' => 1024L,
            'M' => 1024L * 1024,
            'G' => 1024L * 1024 * 1024,
            _ => 1,
        };
        var number = unit == 1 ? value : value[..^1];
        return long.Parse(number, CultureInfo.InvariantCulture) * unit;
    }
}
