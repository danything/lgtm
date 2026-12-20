using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Lgtm.Groups;

namespace Lgtm;

public sealed record Uploaded(bool Ok, List<string> Files);
public sealed record MovedBody(bool Ok, int Moved);
public sealed record Deleted(bool Ok, int Images);

/// <summary>The routes that change things: uploads, deletes, folders, sign-in and the admin's.</summary>
internal static class ApiWrite
{
    private const string BadRequest = "リクエストの形式が正しくありません";

    private static async Task<JsonElement> ReadJson(HttpRequest req)
    {
        try
        {
            var body = await JsonSerializer.DeserializeAsync(req.Body, App.Json.JsonElement);
            if (body.ValueKind == JsonValueKind.Object) return body;
        }
        catch (JsonException)
        {
            // Falls through to the same answer as a non-object body.
        }
        throw new HttpError(400, BadRequest);
    }

    private static string? String(JsonElement o, string name) =>
        o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> type, int status = 200) =>
        TypedResults.Json(value, type, statusCode: status);

    private static readonly IResult OkResult = TypedResults.Text("{\"ok\":true}", "application/json");

    private static long FolderId(string id) =>
        FolderFilter.Parse(id) is { Id: { } found } ? found : throw new HttpError(404, "フォルダが見つかりません");

    public static void Map(WebApplication app)
    {
        app.MapPost("/lgtm/upload", async (HttpRequest req, Accounts accounts, Folders folders, Images images, Grouping grouping) =>
        {
            var userKey = accounts.Require(req);
            IFormCollection form;
            try
            {
                form = await req.ReadFormAsync();
            }
            catch (Exception e) when (e is InvalidDataException or IOException or InvalidOperationException)
            {
                throw new HttpError(400, BadRequest);
            }
            var folderId = FolderFilter.Parse(form["folderId"].ToString() is { Length: > 0 } f ? f : null) is { Id: { } id } ? id : (long?)null;
            if (folderId is { } fid) folders.Require(fid, userKey);
            var created = await images.Create([.. form.Files.GetFiles("files")], userKey, folderId);
            // Not awaited: the tag is copied now, the group shows up a moment later. The
            // worker logs its own failures.
            _ = grouping.GroupLater(created);
            return Json(new Uploaded(true, created), App.Json.Uploaded);
        });

        app.MapPost("/lgtm/delete", async (HttpRequest req, Accounts accounts, Images images) =>
        {
            var userKey = accounts.Require(req);
            var fileName = String(await ReadJson(req), "fileName") ?? throw new HttpError(400, "fileNameを指定してください");
            if (!images.Delete(fileName, userKey))
                throw new HttpError(403, "この画像は削除できません (自分の画像ではないか、削除済みです)");
            return OkResult;
        });

        app.MapPost("/lgtm/move", async (HttpRequest req, Accounts accounts, Folders folders) =>
        {
            var userKey = accounts.Require(req);
            var body = await ReadJson(req);
            var bad = new HttpError(400, $"fileNames({Folders.MoveMax}件まで)とfolderIdを指定してください");
            if (!body.TryGetProperty("fileNames", out var names) || names.ValueKind != JsonValueKind.Array) throw bad;
            var list = names.EnumerateArray().ToList();
            if (list.Count == 0 || list.Count > Folders.MoveMax || list.Any(n => n.ValueKind != JsonValueKind.String)) throw bad;
            long? folderId = !body.TryGetProperty("folderId", out var f) ? throw bad
                : f.ValueKind == JsonValueKind.Null ? null
                : f.ValueKind == JsonValueKind.Number && f.TryGetDouble(out var d) && d == Math.Floor(d) && Math.Abs(d) <= 9007199254740991 ? (long)d
                : throw bad;
            var moved = folders.Move([.. list.Select(n => n.GetString()!)], folderId, userKey);
            if (moved == 0) throw new HttpError(403, "移せる画像がありませんでした");
            return Json(new MovedBody(true, moved), App.Json.MovedBody);
        });

        app.MapGet("/lgtm/folders", (HttpRequest req, Accounts accounts, Folders folders) =>
            Json(folders.List(accounts.Require(req)), App.Json.ListFolder));

        app.MapPost("/lgtm/folders", async (HttpRequest req, Accounts accounts, Folders folders) =>
        {
            var userKey = accounts.Require(req);
            return Json(folders.Create(userKey, String(await ReadJson(req), "name")), App.Json.Folder, 201);
        });

        app.MapPatch("/lgtm/folders/{id}", async (string id, HttpRequest req, Accounts accounts, Folders folders) =>
        {
            var userKey = accounts.Require(req);
            var name = String(await ReadJson(req), "name");
            folders.Rename(FolderId(id), userKey, name);
            return OkResult;
        });

        app.MapDelete("/lgtm/folders/{id}", (string id, HttpRequest req, Accounts accounts, Folders folders) =>
        {
            var userKey = accounts.Require(req);
            return Json(new MovedBody(true, folders.Delete(FolderId(id), userKey)), App.Json.MovedBody);
        });

        // 404 like the page: nobody who cannot use it needs to learn it is here.
        static string RequireAdmin(HttpRequest req, Accounts accounts) =>
            req.Cookies["key"] is { } key && accounts.IsAdmin(key) ? key : throw new HttpError(404, "Not found");

        app.MapPost("/api/admin", async (HttpRequest req, Accounts accounts) =>
        {
            var key = RequireAdmin(req, accounts);
            var body = await ReadJson(req);
            var userKey = String(body, "userKey");
            if (userKey is null || !body.TryGetProperty("admin", out var admin) || admin.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                throw new HttpError(400, "userKeyとadminを指定してください");
            if (accounts.SetAdmin(userKey, admin.GetBoolean(), key) is { } error) throw new HttpError(400, error);
            return OkResult;
        });

        app.MapDelete("/api/admin", async (HttpRequest req, Accounts accounts) =>
        {
            var key = RequireAdmin(req, accounts);
            var userKey = String(await ReadJson(req), "userKey") ?? throw new HttpError(400, "userKeyを指定してください");
            var (error, images) = accounts.Delete(userKey, key);
            if (error is not null) throw new HttpError(400, error);
            return Json(new Deleted(true, images), App.Json.Deleted);
        });

        app.MapGet("/api/gh/oauth", (HttpContext http, Settings settings, GitHub github) =>
        {
            // Max-Age=0 as SvelteKit deletes, rather than an expiry in 1970.
            var gone = Cookie(http, settings);
            gone.MaxAge = TimeSpan.Zero;
            http.Response.Cookies.Append("message", "", gone);
            // A state for this sign-in only, so nobody can finish it with a code of their own.
            var state = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
            var options = Cookie(http, settings);
            options.Path = "/api/gh";
            options.MaxAge = TimeSpan.FromMinutes(10);
            http.Response.Cookies.Append("state", state, options);
            return Results.Redirect(github.Authorize($"{App.Origin(http, settings)}/api/gh/cb", state));
        });

        app.MapGet("/api/gh/cb", async (HttpContext http, Settings settings, GitHub github, Accounts accounts, ILogger<GitHub> log) =>
        {
            IResult Failed(string message)
            {
                http.Response.Cookies.Append("message", message, Cookie(http, settings));
                return Results.Redirect("/");
            }
            var code = http.Request.Query["code"].ToString();
            var state = http.Request.Cookies["state"] ?? "";
            var used = Cookie(http, settings);
            used.Path = "/api/gh";
            used.MaxAge = TimeSpan.Zero;
            http.Response.Cookies.Append("state", "", used);
            if (state == "" || code == "" || !CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(state), Encoding.UTF8.GetBytes(http.Request.Query["state"].ToString())))
                return Failed("不正なリクエストです");
            (string Id, string Login)? user = null;
            try
            {
                if (await github.AccessToken(code, $"{App.Origin(http, settings)}/api/gh/cb") is { } token) user = await github.User(token);
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
            {
                log.LogError(e, "GitHub sign-in failed");
            }
            if (user is not { } u) return Failed("GitHubの認証に失敗しました");
            // One GitHub account keeps one key, or last time's images stop being yours.
            var key = accounts.SignIn(u.Id, u.Login);
            var options = Cookie(http, settings);
            options.MaxAge = Accounts.SessionMaxAge;
            http.Response.Cookies.Append("key", key, options);
            return Results.Redirect("/");
        });
    }

    /// <summary>SvelteKit's defaults: HttpOnly, SameSite=Lax, Secure except on http://localhost.</summary>
    internal static CookieOptions Cookie(HttpContext http, Settings settings) => new()
    {
        Path = "/",
        HttpOnly = true,
        SameSite = SameSiteMode.Lax,
        Secure = !App.Origin(http, settings).StartsWith("http://localhost", StringComparison.Ordinal),
    };
}
