using System.Globalization;
using Lgtm.Groups;

namespace Lgtm;

/// <summary>What every page's frame needs: the head, who is signed in, the theme.</summary>
public sealed record LayoutModel(
    string Title,
    string Path,
    string Origin,
    string? Login,
    bool IsAdmin,
    string Theme,
    string Version,
    string? Description = null,
    bool NoIndex = false,
    string? JsonLd = null)
{
    /// <summary>What the search box shows: the words the top page shows results for.</summary>
    public string? Query { get; init; }
}

/// <summary>A row of the top page: a group or scene with its first tiles.</summary>
public sealed record TopRow(string Key, string Label, long? Count, List<Section> Subs, List<ImageItem> Images, string? Group, string? Scene, string More);

public sealed record TopModel(
    LayoutModel Layout,
    string? Message,
    List<Section> Groups,
    string? Group,
    List<Section> Scenes,
    string? Scene,
    string? Q,
    long? Found,
    List<string> Popular,
    List<ImageItem> Images,
    List<TopRow> Rows);

public sealed record MineModel(LayoutModel Layout, List<Folder> Folders, FolderFilter? Folder, List<ImageItem> Images);

public sealed record AdminModel(LayoutModel Layout, List<AdminUser> Users, LgtmAdmin Lgtm);

/// <summary>The three pages, rendered whole on the server; client/app.ts adds the rest.</summary>
internal static class Pages
{
    private static string Theme(HttpRequest req) => req.Cookies["theme"] is "light" or "dark" ? req.Cookies["theme"]! : "system";

    private static LayoutModel Layout(HttpContext http, Settings settings, Accounts accounts, string title, string? description = null, bool noIndex = false, string? jsonLd = null)
    {
        var key = http.Request.Cookies["key"];
        return new LayoutModel(title, http.Request.Path.Value ?? "/", App.Origin(http, settings), accounts.Find(key)?.Login, accounts.IsAdmin(key),
            Theme(http.Request), settings.Version, description, noIndex, jsonLd)
        {
            Query = http.Request.Path == "/" ? http.Request.Query["q"].ToString() : null,
        };
    }

    /// <summary>A link to the top page with these set; null values are left out.</summary>
    public static string TopHref(params (string Name, string? Value)[] query)
    {
        var parts = query.Where(p => p.Value is not null).Select(p => $"{p.Name}={Uri.EscapeDataString(p.Value!)}").ToList();
        return parts.Count == 0 ? "/" : "/?" + string.Join("&", parts);
    }

    private const string TopTitle = "LGTM画像ジェネレーター｜GIF対応・ワンクリックでコピーしてGitHubに貼れる";
    private const string TopDescription = "画像やGIFをドラッグ&ドロップするだけでLGTM画像を作成。アニメーションもそのまま残ります。みんなが作ったLGTM画像はクリックひとつで貼り付け用の画像タグをコピーでき、GitHubのプルリクエストのレビューにそのまま貼れます。";

    public static void Map(WebApplication app)
    {
        app.MapGet("/", IResult (HttpContext http, Settings settings, Accounts accounts, Images images) =>
        {
            var req = http.Request;
            var wkey = req.Cookies["key"];
            string? param = req.Query["group"];
            var group = param == "all" ? "all" : Kinds.IsGroup(param) ? param : null;
            string? sceneParam = req.Query["scene"];
            var scene = group == "person" && Kinds.IsScene(sceneParam) ? sceneParam : null;
            var q = Limits.ParseQuery(req.Query["q"]);
            // A search counts only what it finds.
            var groups = images.GroupSections(q);
            // The top shows 人's scenes too, beside its row, so they are not hidden.
            var scenes = group == "person" || (group is null && q is null) ? images.SceneSections(q) : [];
            var origin = App.Origin(http, settings);
            var jsonLd = JsonLd(origin + "/");
            // A message is for once.
            if (req.Cookies["message"] is not null) http.Response.Headers.CacheControl = "no-store";
            var layout = Layout(http, settings, accounts, TopTitle, TopDescription, jsonLd: jsonLd);
            var oneGroup = group == "all" ? null : group;
            TopModel Model(long? found, List<string> popular, List<ImageItem> list, List<TopRow> rows) =>
                new(layout, req.Cookies["message"], groups, group, scenes, scene, q, found, popular, list, rows);

            // A search is one long gallery, best match first, in a group or scene if one is open.
            if (q is not null)
            {
                long found = scene is not null ? scenes.FirstOrDefault(s => s.Key == scene)?.Count ?? 0
                    : oneGroup is not null ? groups.FirstOrDefault(g => g.Key == oneGroup)?.Count ?? 0
                    : groups.Sum(g => g.Count);
                return Slices.Top.Create(Model(found,
                    // Words that do find something, for a search that found nothing.
                    found == 0 ? images.PopularTags(12) : [],
                    images.Get(0, Limits.FirstLimit, false, wkey, null, new TopFilter(oneGroup, scene, q)), []));
            }
            // The filter goes with the row so it can fetch more as it scrolls sideways.
            List<ImageItem> Strip(string? g, string? s) => images.Get(0, Limits.StripLimit, false, wkey, null, new TopFilter(g, s));

            // 人 opens as a row per scene, like the top does per group.
            if (group == "person" && scene is null)
                return Slices.Top.Create(Model(null, [], [],
                    [.. scenes.Select(s => new TopRow(s.Key, s.Label, s.Count, [], Strip(group, s.Key), group, s.Key, $"/?group=person&scene={s.Key}"))]));
            // One group or scene, or every picture newest first, as one long gallery.
            if (group is not null)
                return Slices.Top.Create(Model(null, [], images.Get(0, Limits.FirstLimit, false, wkey, null, new TopFilter(oneGroup, scene)), []));
            // Otherwise a row per group, after the newest.
            return Slices.Top.Create(Model(null, [], [],
            [
                new TopRow("all", "新着", null, [], Strip(null, null), null, null, "/?group=all"),
                .. groups.Select(g => new TopRow(g.Key, g.Label, g.Count, g.Key == "person" ? scenes : [], Strip(g.Key, null), g.Key, null, $"/?group={g.Key}")),
            ]));
        });

        app.MapGet("/mine", IResult (HttpContext http, Settings settings, Accounts accounts, Folders folders, Images images) =>
        {
            var wkey = http.Request.Cookies["key"];
            // The header does not offer this page signed out either.
            if (wkey is null || accounts.Find(wkey) is null) return Results.Redirect("/", preserveMethod: true);
            var list = folders.List(wkey);
            var folder = FolderFilter.Parse(http.Request.Query["folder"]);
            // A deleted or someone else's folder falls back to all.
            if (folder is { Id: { } id } && !list.Any(f => f.Id == id)) folder = null;
            return Slices.Mine.Create(new MineModel(Layout(http, settings, accounts, "自分の画像｜LGTM", noIndex: true), list, folder,
                images.Get(0, Limits.FirstLimit, true, wkey, folder)));
        });

        app.MapGet("/admin", IResult (HttpContext http, Settings settings, Accounts accounts) =>
        {
            // 404 rather than 403: there is no reason to tell anyone this page is here.
            if (!accounts.IsAdmin(http.Request.Cookies["key"])) return NotFound(http, settings, accounts);
            // Everyone's accounts are on it.
            http.Response.Headers.CacheControl = "no-store";
            return Slices.Admin.Create(new AdminModel(Layout(http, settings, accounts, "管理｜LGTM", noIndex: true), accounts.Users(), accounts.Stats()));
        });
    }

    // The messages are the old ones: SvelteKit's own for an unknown path, the app's for /admin.
    public static IResult NotFound(HttpContext http, Settings settings, Accounts accounts, string message = "Not found")
    {
        var page = Slices.Error.Create(new ErrorModel(Layout(http, settings, accounts, "404", noIndex: true), 404, message));
        page.StatusCode = 404;
        return page;
    }

    /// <summary>The structured data that asks search engines to show the site's name and the app's kind.</summary>
    private static string JsonLd(string url)
    {
        using var buffer = new MemoryStream();
        using (var w = new System.Text.Json.Utf8JsonWriter(buffer, new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
        {
            w.WriteStartObject();
            w.WriteString("@context", "https://schema.org");
            w.WriteString("@type", "WebApplication");
            w.WriteString("name", "LGTM");
            w.WriteString("alternateName", "LGTM画像ジェネレーター");
            w.WriteString("url", url);
            w.WriteString("description", TopDescription);
            w.WriteString("applicationCategory", "DeveloperApplication");
            w.WriteString("operatingSystem", "Any");
            w.WriteString("inLanguage", "ja");
            w.WriteStartObject("offers");
            w.WriteString("@type", "Offer");
            w.WriteString("price", "0");
            w.WriteString("priceCurrency", "JPY");
            w.WriteEndObject();
            w.WriteEndObject();
        }
        // Inside <script>, so no "</" may close it early.
        return System.Text.Encoding.UTF8.GetString(buffer.ToArray()).Replace("</", "<\\/", StringComparison.Ordinal);
    }

    // Japanese style for the admin page: 1,234 and 2026/12/20 9:05 in JST.
    public static string Number(long n) => n.ToString("#,0", CultureInfo.InvariantCulture);

    public static string JstDateTime(long ms)
    {
        var t = DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(TimeSpan.FromHours(9));
        return t.ToString("yyyy/MM/dd H:mm", CultureInfo.InvariantCulture);
    }
}

public sealed record ErrorModel(LayoutModel Layout, int Status, string Message);


public sealed record TileModel(ImageItem File, int Index, bool Strip, bool Selectable, bool Lazy);

/// <summary>A gallery: its first tiles and what it asks /lgtm/images for the rest.</summary>
public sealed record GalleryModel(List<ImageItem> Items, bool Find = false, string? Group = null, string? Scene = null, string? Q = null,
    bool Strip = false, bool Selectable = false, FolderFilter? Folder = null, bool Lazy = false)
{
    public string FolderParam => Folder is { None: true } ? "none" : Folder?.Id?.ToString(CultureInfo.InvariantCulture) ?? "";
}
