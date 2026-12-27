using Microsoft.Extensions.FileProviders;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using Lgtm.Groups;

namespace Lgtm;

public sealed record ErrorBody(string Error);
public sealed record MessageBody(string Message);
public sealed record Health(string Status);

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web)]
[JsonSerializable(typeof(ErrorBody))]
[JsonSerializable(typeof(MessageBody))]
[JsonSerializable(typeof(Health))]
[JsonSerializable(typeof(List<ImageItem>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(JsonElement))]
[JsonSerializable(typeof(TokenRequest))]
[JsonSerializable(typeof(Uploaded))]
[JsonSerializable(typeof(MovedBody))]
[JsonSerializable(typeof(Deleted))]
[JsonSerializable(typeof(Folder))]
[JsonSerializable(typeof(List<Folder>))]
public sealed partial class LgtmJson : JsonSerializerContext;

/// <summary>The app, as Program.cs and the tests build it.</summary>
public static class App
{
    /// <summary>As JSON.stringify: Japanese and &lt; &gt; &amp; written as they are.</summary>
    internal static readonly LgtmJson Json = new(new JsonSerializerOptions(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    });

    public static WebApplication Build(Settings settings, Action<WebApplicationBuilder>? configure = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls(settings.Urls);
        builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = settings.BodySizeLimit);
        builder.Services.Configure<HostOptions>(o => o.ShutdownTimeout = settings.ShutdownTimeout);
        builder.Logging.AddFilter("Microsoft.AspNetCore", LogLevel.Warning);
        builder.Services.ConfigureHttpJsonOptions(o =>
        {
            o.SerializerOptions.TypeInfoResolverChain.Insert(0, LgtmJson.Default);
            o.SerializerOptions.Encoder = Json.Options.Encoder;
        });
        // Cloudflare compresses too, but not on the home network or the VPN, which come here directly.
        builder.Services.AddResponseCompression(o => o.EnableForHttps = true);
        builder.Services.AddSingleton(settings);
        builder.Services.AddSingleton(new Db(settings.DbPath));
        builder.Services.AddSingleton<Images>();
        builder.Services.AddSingleton<Grouping>();
        builder.Services.AddSingleton<Accounts>();
        builder.Services.AddSingleton<Folders>();
        // Made once and kept, so connections are remade every 5 minutes to pick up DNS changes.
        builder.Services.AddHttpClient<GitHub>().ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler { PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
        configure?.Invoke(builder);

        var app = builder.Build();
        // Before the first request, so no image is rendered without its size.
        app.Services.GetRequiredService<Images>().BackfillSizes();
        // In the background once listening: the first start runs the model over every picture.
        var grouping = app.Services.GetRequiredService<Grouping>();
        app.Lifetime.ApplicationStarted.Register(() => Task.Run(async () =>
        {
            try
            {
                await grouping.Start();
            }
            catch (Exception e)
            {
                app.Logger.LogError(e, "grouping stopped");
            }
        }));

        app.UseResponseCompression();

        // A trailing slash is taken off with a 308, as SvelteKit's trailingSlash: "never",
        // and to the same relative place (/api/health/ goes to ../health).
        app.Use((http, next) =>
        {
            var path = http.Request.Path.Value ?? "/";
            if (path.Length > 1 && path.EndsWith('/'))
            {
                http.Response.StatusCode = StatusCodes.Status308PermanentRedirect;
                var trimmed = path.TrimEnd('/');
                http.Response.Headers.Location = "../" + trimmed[(trimmed.LastIndexOf('/') + 1)..] + http.Request.QueryString;
                return Task.CompletedTask;
            }
            return next(http);
        });

        // HttpError is the caller's fault and goes back as { error }; anything else
        // is a bug, logged and answered 500.
        app.Use(async (http, next) =>
        {
            try
            {
                await next(http);
            }
            catch (HttpError e) when (!http.Response.HasStarted)
            {
                await TypedResults.Json(new ErrorBody(e.Message), Json.ErrorBody, statusCode: e.Status).ExecuteAsync(http);
            }
            catch (BadHttpRequestException e) when (!http.Response.HasStarted)
            {
                http.Response.StatusCode = e.StatusCode;
            }
            catch (Exception e) when (!http.Response.HasStarted)
            {
                // The path may carry a decoded line break (%0A); drop them so it cannot forge log lines.
                app.Logger.LogError(e, "{Method} {Path}", OneLine(http.Request.Method), OneLine(http.Request.Path.ToString()));
                await TypedResults.Json(new MessageBody("サーバーでエラーが起きました"), Json.MessageBody, statusCode: 500).ExecuteAsync(http);
            }
        });

        // SvelteKit's CSRF check: a form-like body (or none) from another site is refused.
        app.Use((http, next) =>
        {
            var req = http.Request;
            if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method) && !HttpMethods.IsOptions(req.Method)
                && (req.ContentType?.Split(';')[0].Trim().ToLowerInvariant() ?? "") is "" or "application/x-www-form-urlencoded" or "multipart/form-data" or "text/plain"
                && req.Headers.Origin.ToString() != Origin(http, settings))
            {
                var message = $"Cross-site {req.Method} form submissions are forbidden";
                // JSON only when asked for exactly; otherwise bare text with no type, which reaches the client as octet-stream.
                if (req.Headers.Accept.ToString() == "application/json")
                    return TypedResults.Json(new MessageBody(message), Json.MessageBody, statusCode: 403).ExecuteAsync(http);
                http.Response.StatusCode = 403;
                http.Response.ContentType = "application/octet-stream";
                return http.Response.WriteAsync(message);
            }
            return next(http);
        });

        app.UseHtmx(settings);

        // static/ at the top (favicons, og.png, robots.txt) and the built client
        // under /client. The client keeps its names across releases, so the
        // browser asks again each time (304 when unchanged).
        if (Directory.Exists(settings.StaticDir))
            app.UseStaticFiles(new StaticFileOptions { FileProvider = new PhysicalFileProvider(Path.GetFullPath(settings.StaticDir)) });
        if (Directory.Exists(settings.ClientDir))
            app.UseStaticFiles(new StaticFileOptions
            {
                FileProvider = new PhysicalFileProvider(Path.GetFullPath(settings.ClientDir)),
                RequestPath = "/client",
                OnPrepareResponse = c => c.Context.Response.Headers.CacheControl = "no-cache",
            });

        Api.Map(app);
        ApiWrite.Map(app);
        Pages.Map(app);
        // Any other page: the 404 page in the site's frame.
        app.MapFallback(IResult (HttpContext http, Settings s, Accounts accounts) => Pages.NotFound(http, s, accounts, "Not Found"));
        return app;
    }

    /// <summary>Line breaks removed, so a logged request value stays on its own line.</summary>
    static string OneLine(string s) => s.Replace("\r", "").Replace("\n", "");

    /// <summary>This server's origin; behind the proxy, from PROTOCOL_HEADER and HOST_HEADER (adapter-bun's).</summary>
    // https unless the proxy says otherwise, as adapter-bun: it does not trust the
    // connection's own scheme, which behind a proxy is always http.
    internal static string Origin(HttpContext http, Settings settings)
    {
        if (settings.Origin is { } origin) return origin;
        var req = http.Request;
        var proto = settings.ProtocolHeader is { } ph && req.Headers[ph] is [{ Length: > 0 } p] ? p.Split(',')[0].Trim() : "https";
        var host = settings.HostHeader is { } hh && req.Headers[hh] is [{ Length: > 0 } x] ? x.Split(',')[0].Trim() : req.Host.Value;
        return $"{proto}://{host}";
    }
}
