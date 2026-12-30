using System.Text.Json;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace GoogleHealthDashboard;

internal sealed class GoogleTokens(IHttpClientFactory http, DashboardSettings settings, TimeProvider clock)
{
    internal sealed class ReconnectException : Exception;

    internal static string[] ReadScopes(string? granted) => (granted ?? "")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries)
        .Where(GoogleScopes.Names.ContainsKey).Distinct(StringComparer.Ordinal).Order().ToArray();

    internal GoogleGrant? FromSignIn(OpenIdConnectMessage tokens, GoogleGrant? previous)
    {
        var refresh = tokens.RefreshToken ?? previous?.RefreshToken;
        if (string.IsNullOrEmpty(tokens.AccessToken) || string.IsNullOrEmpty(refresh))
            return null;
        var lifetime = int.TryParse(tokens.ExpiresIn, out var seconds) ? seconds : 0;
        return new(tokens.AccessToken, refresh, clock.GetUtcNow().AddSeconds(lifetime), ReadScopes(tokens.Scope));
    }

    internal async Task<GoogleGrant> RefreshAsync(GoogleGrant grant, CancellationToken ct)
    {
        using var client = http.CreateClient("oauth");
        using var content = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["client_id"] = settings.ClientId!,
            ["client_secret"] = settings.ClientSecret!,
            ["refresh_token"] = grant.RefreshToken,
            ["grant_type"] = "refresh_token"
        });
        using var response = await client.PostAsync("token", content, ct);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        if (!response.IsSuccessStatusCode && result.TryGetProperty("error", out var error)
            && error.GetString() == "invalid_grant")
            throw new ReconnectException();
        response.EnsureSuccessStatusCode();
        if (!result.TryGetProperty("access_token", out var access) || access.GetString() is not { Length: > 0 } token ||
            !result.TryGetProperty("expires_in", out var expires) || !expires.TryGetInt32(out var lifetime))
            throw new JsonException("Incomplete token response.");
        var scopes = result.TryGetProperty("scope", out var scope) ? ReadScopes(scope.GetString()) : grant.Scopes;
        if (scopes.Length == 0)
            throw new ReconnectException();
        var refresh = result.TryGetProperty("refresh_token", out var replacement) ? replacement.GetString() : null;
        return new(token, refresh ?? grant.RefreshToken, clock.GetUtcNow().AddSeconds(lifetime), scopes);
    }

    internal async Task<bool> RevokeAsync(string token)
    {
        using var client = http.CreateClient("oauth");
        using var content = new FormUrlEncodedContent([new("token", token)]);
        try
        {
            using var response = await client.PostAsync("revoke", content);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }
}
