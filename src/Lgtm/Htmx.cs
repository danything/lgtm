using System.Diagnostics;

namespace Lgtm;

/// <summary>What pages swapped in by htmx need from the server.</summary>
public static class Htmx
{
    /// <summary>
    /// A page left open across a release runs the old scripts, so it is opened again in full.
    /// The browser keeps a page 30 seconds, for going back; one that should not be kept says no-store itself.
    /// The copies are of no use once a cookie changes, so every change to the data changes one.
    /// </summary>
    public static void UseHtmx(this WebApplication app, Settings settings) =>
        app.Use((http, next) =>
        {
            var req = http.Request;
            var res = http.Response;
            if (!HttpMethods.IsGet(req.Method) && !HttpMethods.IsHead(req.Method))
            {
                res.Cookies.Append("changed", $"{Stopwatch.GetTimestamp()}", new() { HttpOnly = true, SameSite = SameSiteMode.Lax, Secure = App.Origin(http, settings).StartsWith("https:", StringComparison.Ordinal) });
                return next(http);
            }
            if (req.Headers["HX-Request"] == "true" && req.Headers["HX-Version"] != settings.Version)
            {
                res.Headers.CacheControl = "no-store";
                res.Headers["HX-Redirect"] = App.Origin(http, settings) + req.Path.ToUriComponent() + req.QueryString.ToUriComponent();
                return Task.CompletedTask;
            }
            res.OnStarting(() =>
            {
                if (res.Headers.CacheControl.Count > 0) return Task.CompletedTask;
                if (res.StatusCode == StatusCodes.Status200OK && res.ContentType?.StartsWith("text/html", StringComparison.Ordinal) == true)
                {
                    res.Headers.CacheControl = "private, max-age=30";
                    res.Headers.AppendCommaSeparatedValues("Vary", "Cookie");
                }
                // Going back takes a kept redirect however old it is.
                else if (res.StatusCode >= 300 && res.StatusCode != StatusCodes.Status304NotModified) res.Headers.CacheControl = "no-store";
                return Task.CompletedTask;
            });
            return next(http);
        });
}
