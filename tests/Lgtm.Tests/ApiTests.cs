using System.Net;
using System.Net.Http.Headers;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace Lgtm.Tests;

/// <summary>
/// The app over HTTP on a free port: what only shows between requests (the CSRF
/// check, the sign-in state, redirects, input checks, who may see /api/admin).
/// </summary>
[TestClass]
public sealed class ApiTests(TestContext testContext)
{
    private sealed class Server : IAsyncDisposable
    {
        public Scratch Scratch { get; }
        public WebApplication App { get; }
        public HttpClient Http { get; }
        public string Key { get; }
        public string Origin => "https://" + Http.BaseAddress!.Authority;

        private Server(Scratch scratch, WebApplication app, string key)
        {
            Scratch = scratch;
            App = app;
            Key = key;
            var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
            Http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { BaseAddress = new Uri(address) };
        }

        public static async Task<Server> Start(CancellationToken cancel)
        {
            var scratch = new Scratch();
            var app = Lgtm.App.Build(scratch.Settings with { AdminLogins = ["boss"] });
            await app.StartAsync(cancel);
            var key = app.Services.GetRequiredService<Accounts>().SignIn("1", "someone");
            return new Server(scratch, app, key);
        }

        public HttpRequestMessage Request(HttpMethod method, string path, HttpContent? body = null, string? origin = null, string? cookie = null)
        {
            var req = new HttpRequestMessage(method, path) { Content = body };
            req.Headers.Add("Origin", origin ?? Origin);
            if ((cookie ?? $"key={Key}") is { Length: > 0 } c) req.Headers.Add("Cookie", c);
            return req;
        }

        public async ValueTask DisposeAsync()
        {
            Http.Dispose();
            await App.StopAsync();
            await App.DisposeAsync();
            Scratch.Dispose();
        }
    }

    private static StringContent JsonBody(string json) => new(json, Encoding.UTF8, "application/json");

    private static MultipartFormDataContent Upload(byte[] webp)
    {
        var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(webp);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/webp");
        form.Add(file, "files", "a.webp");
        return form;
    }

    [TestMethod]
    public async Task PagesAreCompressed()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var req = s.Request(HttpMethod.Get, "/");
        req.Headers.Add("Accept-Encoding", "gzip");
        var res = await s.Http.SendAsync(req, testContext.CancellationToken);
        Assert.AreEqual("gzip", res.Content.Headers.ContentEncoding.ToString());
    }

    [TestMethod]
    public async Task RefusesFormsAndBodilessWritesFromOtherSites()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var cancel = testContext.CancellationToken;
        var upload = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/upload", Upload(Scratch.Webp(4, 3)), "https://evil.example"), cancel);
        Assert.AreEqual(HttpStatusCode.Forbidden, upload.StatusCode);
        Assert.AreEqual("Cross-site POST form submissions are forbidden", await upload.Content.ReadAsStringAsync(cancel));
        var delete = await s.Http.SendAsync(s.Request(HttpMethod.Delete, "/lgtm/folders/1", origin: "https://evil.example"), cancel);
        Assert.AreEqual(HttpStatusCode.Forbidden, delete.StatusCode);
        // JSON is not a form: a page elsewhere cannot send it without CORS.
        var json = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/folders", JsonBody("""{"name":"x"}"""), "https://evil.example"), cancel);
        Assert.AreEqual(HttpStatusCode.Created, json.StatusCode);
    }

    [TestMethod]
    public async Task UploadsMovesAndChecksWhatItIsGiven()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var cancel = testContext.CancellationToken;
        var up = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/upload", Upload(Scratch.Webp(4, 3))), cancel);
        Assert.AreEqual(HttpStatusCode.OK, up.StatusCode);
        var name = System.Text.Json.JsonDocument.Parse(await up.Content.ReadAsStringAsync(cancel)).RootElement.GetProperty("files")[0].GetString();
        var folder = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/folders", JsonBody("""{"name":"f"}""")), cancel);
        Assert.AreEqual("""{"id":1,"name":"f","images":0}""", await folder.Content.ReadAsStringAsync(cancel));
        var moved = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/move", JsonBody($$"""{"fileNames":["{{name}}"],"folderId":1}""")), cancel);
        Assert.AreEqual("""{"ok":true,"moved":1}""", await moved.Content.ReadAsStringAsync(cancel));
        foreach (var bad in new[] { """{"fileNames":[],"folderId":1}""", """{"fileNames":["a"]}""", """{"fileNames":["a"],"folderId":1.5}""", "nope" })
        {
            var res = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/move", JsonBody(bad)), cancel);
            Assert.AreEqual(HttpStatusCode.BadRequest, res.StatusCode, bad);
        }
        var signedOut = await s.Http.SendAsync(s.Request(HttpMethod.Get, "/lgtm/folders", cookie: ""), cancel);
        Assert.AreEqual(HttpStatusCode.Unauthorized, signedOut.StatusCode);
    }

    [TestMethod]
    public async Task HidesTheAdminApiFromEveryoneElse()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var res = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/api/admin", JsonBody("""{"userKey":"x","admin":true}""")), testContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.NotFound, res.StatusCode);
    }

    [TestMethod]
    public async Task SignInNeedsTheStateItWasGiven()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var cancel = testContext.CancellationToken;
        var start = await s.Http.SendAsync(s.Request(HttpMethod.Get, "/api/gh/oauth", cookie: ""), cancel);
        Assert.AreEqual(HttpStatusCode.Redirect, start.StatusCode);
        var state = start.Headers.GetValues("Set-Cookie").Single(c => c.StartsWith("state=", StringComparison.Ordinal)).Split(';')[0]["state=".Length..];
        Assert.Contains($"state={state}", start.Headers.Location!.ToString());
        // Another sign-in's state, or none: refused before GitHub is asked.
        foreach (var cookie in new[] { "state=other", "" })
        {
            var back = await s.Http.SendAsync(s.Request(HttpMethod.Get, $"/api/gh/cb?code=x&state={state}", cookie: cookie), cancel);
            Assert.AreEqual("/", back.Headers.Location!.ToString());
            Assert.Contains(c => c.StartsWith("message=%E4%B8%8D%E6%AD%A3", StringComparison.Ordinal), back.Headers.GetValues("Set-Cookie"), cookie);
        }
    }

    [TestMethod]
    public async Task TakesTheTrailingSlashOffRelatively()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var res = await s.Http.GetAsync("/api/health/?a=1", testContext.CancellationToken);
        Assert.AreEqual(HttpStatusCode.PermanentRedirect, res.StatusCode);
        Assert.AreEqual("../health?a=1", res.Headers.Location!.ToString());
    }

    [TestMethod]
    public async Task ServesPagesAndTheirStatuses()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var cancel = testContext.CancellationToken;
        var top = await s.Http.SendAsync(s.Request(HttpMethod.Get, "/"), cancel);
        Assert.AreEqual(HttpStatusCode.OK, top.StatusCode);
        Assert.AreEqual("text/html", top.Content.Headers.ContentType!.MediaType);
        var html = await top.Content.ReadAsStringAsync(cancel);
        Assert.Contains("<main data-c=\"layout\">", html);
        Assert.Contains("href=\"/mine\"", html);

        // Signed out, /mine goes to the top; /admin and unknown paths are the 404 page.
        var mine = await s.Http.SendAsync(s.Request(HttpMethod.Get, "/mine", cookie: ""), cancel);
        Assert.AreEqual(HttpStatusCode.TemporaryRedirect, mine.StatusCode);
        Assert.AreEqual("/", mine.Headers.Location!.OriginalString);
        var admin = await s.Http.SendAsync(s.Request(HttpMethod.Get, "/admin"), cancel);
        Assert.AreEqual(HttpStatusCode.NotFound, admin.StatusCode);
        Assert.Contains("Not found", await admin.Content.ReadAsStringAsync(cancel));
        var nope = await s.Http.SendAsync(s.Request(HttpMethod.Get, "/nope"), cancel);
        Assert.AreEqual(HttpStatusCode.NotFound, nope.StatusCode);
        Assert.Contains("Not Found", await nope.Content.ReadAsStringAsync(cancel));
    }

    [TestMethod]
    public async Task PagesAreKeptBrieflyAndReopenedAcrossReleases()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var cancel = testContext.CancellationToken;
        var top = await s.Http.SendAsync(s.Request(HttpMethod.Get, "/"), cancel);
        Assert.AreEqual(TimeSpan.FromSeconds(30), top.Headers.CacheControl!.MaxAge);
        Assert.Contains("Cookie", top.Headers.Vary);
        // Not kept: errors, redirects, a one-time message, the admin page.
        var boss = $"key={s.App.Services.GetRequiredService<Accounts>().SignIn("2", "boss")}";
        foreach (var (path, cookie) in new[] { ("/nope", ""), ("/mine", ""), ("/", "message=x"), ("/admin", boss) })
            Assert.IsTrue((await s.Http.SendAsync(s.Request(HttpMethod.Get, path, cookie: cookie), cancel)).Headers.CacheControl!.NoStore, path);
        // A change makes the kept ones of no use.
        var made = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/folders", JsonBody("""{"name":"x"}""")), cancel);
        Assert.Contains(c => c.StartsWith("changed=", StringComparison.Ordinal), made.Headers.GetValues("Set-Cookie"));
        async Task<bool> Reopens(string version)
        {
            var req = s.Request(HttpMethod.Get, "/?q=a");
            req.Headers.Add("HX-Request", "true");
            req.Headers.Add("HX-Version", version);
            return (await s.Http.SendAsync(req, cancel)).Headers.TryGetValues("HX-Redirect", out var to) && to.Single().EndsWith("/?q=a", StringComparison.Ordinal);
        }
        Assert.IsFalse(await Reopens("dev"));
        Assert.IsTrue(await Reopens("old"));
    }

    [TestMethod]
    public async Task AnswersAPicturesTagsAsAList()
    {
        await using var s = await Server.Start(testContext.CancellationToken);
        var cancel = testContext.CancellationToken;
        // No model in the tests, so an upload has no tags yet; an unknown name has none either.
        var up = await s.Http.SendAsync(s.Request(HttpMethod.Post, "/lgtm/upload", Upload(Scratch.Webp(4, 3))), cancel);
        var name = System.Text.Json.JsonDocument.Parse(await up.Content.ReadAsStringAsync(cancel)).RootElement.GetProperty("files")[0].GetString();
        s.Scratch.Exec("INSERT INTO lImageTag (tag, imageId, score) SELECT '猫', id, 0.2 FROM lImage");
        s.Scratch.Exec("INSERT INTO lImageTag (tag, imageId, score) SELECT 'ピース', id, 0.5 FROM lImage");
        var res = await s.Http.GetAsync($"/lgtm/images/{name}/tags", cancel);
        Assert.AreEqual(HttpStatusCode.OK, res.StatusCode);
        Assert.AreEqual("""["ピース","猫"]""", await res.Content.ReadAsStringAsync(cancel));
        var none = await s.Http.GetAsync("/lgtm/images/nope.webp/tags", cancel);
        Assert.AreEqual("[]", await none.Content.ReadAsStringAsync(cancel));
    }
}
