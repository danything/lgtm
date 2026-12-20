using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace Lgtm;

/// <summary>Sign-in only: the token is used once to ask who arrived, then dropped.</summary>
public sealed class GitHub(HttpClient http, Settings settings, ILogger<GitHub> log)
{
    private const string AuthorizeUrl = "https://github.com/login/oauth/authorize";
    private const string TokenUrl = "https://github.com/login/oauth/access_token";
    private const string UserUrl = "https://api.github.com/user";

    public string Authorize(string redirectUri, string state) =>
        $"{AuthorizeUrl}?client_id={Uri.EscapeDataString(settings.GitHubClientId)}&redirect_uri={Uri.EscapeDataString(redirectUri)}&scope=read%3Auser&state={Uri.EscapeDataString(state)}";

    private async Task<JsonElement?> Read(HttpResponseMessage res, string what)
    {
        if (res.IsSuccessStatusCode) return await res.Content.ReadFromJsonAsync(App.Json.JsonElement);
        log.LogError("GitHub {What}: {Status}", what, (int)res.StatusCode);
        return null;
    }

    public async Task<string?> AccessToken(string code, string redirectUri)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, TokenUrl)
        {
            Content = JsonContent.Create(new TokenRequest(settings.GitHubClientId, settings.GitHubClientSecret, code, redirectUri), App.Json.TokenRequest),
        };
        // Otherwise GitHub answers form-urlencoded.
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var res = await http.SendAsync(req, cts.Token);
        return await Read(res, "token") is { ValueKind: JsonValueKind.Object } body
            && body.TryGetProperty("access_token", out var t) && t.ValueKind == JsonValueKind.String ? t.GetString() : null;
    }

    public async Task<(string Id, string Login)?> User(string token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, UserUrl);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        // GitHub rejects API requests without one.
        req.Headers.UserAgent.ParseAdd("lgtm-doany-io");
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using var res = await http.SendAsync(req, cts.Token);
        if (await Read(res, "user") is not { ValueKind: JsonValueKind.Object } body) return null;
        if (!body.TryGetProperty("id", out var id) || id.ValueKind != JsonValueKind.Number) return null;
        if (!body.TryGetProperty("login", out var login) || login.ValueKind != JsonValueKind.String) return null;
        return (id.GetRawText(), login.GetString()!);
    }
}

public sealed record TokenRequest(
    [property: System.Text.Json.Serialization.JsonPropertyName("client_id")] string ClientId,
    [property: System.Text.Json.Serialization.JsonPropertyName("client_secret")] string ClientSecret,
    [property: System.Text.Json.Serialization.JsonPropertyName("code")] string Code,
    [property: System.Text.Json.Serialization.JsonPropertyName("redirect_uri")] string RedirectUri);
