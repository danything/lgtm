using System.Globalization;
using Lgtm.Groups;

namespace Lgtm;

/// <summary>The routes that answer JSON and files, with the Bun version's URLs and shapes.</summary>
internal static class Api
{
    /// <summary>Math.floor(Number(value) || fallback), kept within int.</summary>
    private static int Int(string? value, int fallback)
    {
        var text = value?.Trim();
        var d = string.IsNullOrEmpty(text) ? 0
            : double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) ? parsed : double.NaN;
        if (d == 0 || double.IsNaN(d)) d = fallback;
        return (int)Math.Clamp(Math.Floor(d), int.MinValue, int.MaxValue);
    }

    public static void Map(WebApplication app)
    {
        // Kubernetes probes this during a rolling update: a new pod only joins the
        // Service once it answers, so the old pod keeps serving until the replacement
        // can reach the database on the shared volume.
        app.MapGet("/api/health", (Db db, HttpResponse res) =>
        {
            using var c = db.Open();
            c.Long("SELECT 1");
            res.Headers.CacheControl = "no-store";
            return TypedResults.Json(new Health("ok"), App.Json.Health);
        });

        app.MapGet("/lgtm/images", (HttpRequest req, Images images) =>
        {
            var query = req.Query;
            var offset = Math.Max(0, Int(query["offset"], 0));
            // Capped so a hand-written URL cannot ask for the whole table.
            var limit = Math.Min(Limits.PerPage, Math.Max(1, Int(query["limit"], Limits.PerPage)));
            string? group = query["group"], scene = query["scene"];
            return TypedResults.Json(images.Get(offset, limit, query["find"] == "true", req.Cookies["key"],
                FolderFilter.Parse(query["folder"]),
                new TopFilter(Kinds.IsGroup(group) ? group : null, Kinds.IsScene(scene) ? scene : null, Limits.ParseQuery(query["q"]))),
                App.Json.ListImageItem);
        });

        app.MapGet("/images/{filename}", (string filename, Images images) =>
        {
            var path = Path.GetFullPath(images.PathOf(filename));
            if (filename.Contains('/') || filename.Contains("..", StringComparison.Ordinal) || !File.Exists(path))
                return Results.Text("Not found", statusCode: 404);
            // Names are fresh uuids and never rewritten; without this Cloudflare
            // revalidated every four hours.
            return new ImmutableFile(path);
        });

        // Only the top page is for search engines; /mine and /admin need a sign-in
        // and are kept out by robots.txt and noindex.
        app.MapGet("/sitemap.xml", (HttpContext http, Settings settings) => Results.Text($"""
            <?xml version="1.0" encoding="UTF-8"?>
            <urlset xmlns="http://www.sitemaps.org/schemas/sitemap/0.9">
            	<url><loc>{App.Origin(http, settings)}/</loc></url>
            </urlset>

            """, "application/xml; charset=utf-8"));
    }

    private sealed class ImmutableFile(string path) : IResult
    {
        public Task ExecuteAsync(HttpContext http)
        {
            http.Response.Headers.CacheControl = "public, max-age=31536000, immutable";
            return Results.File(path, "image/webp").ExecuteAsync(http);
        }
    }
}
