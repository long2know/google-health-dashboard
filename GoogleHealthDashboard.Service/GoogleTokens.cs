using System.Net;
using System.Text.Json;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace GoogleHealthDashboard;

internal sealed class GoogleTokens(IHttpClientFactory http, DashboardSettings settings, TimeProvider clock)
{
    internal sealed class ReconnectException(HttpStatusCode? status = null)
        : HttpRequestException("Google authorization needs to be renewed.", null, status);

    internal static string[] ReadScopes(string? granted)
    {
        var scopes = (granted ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Where(GoogleScopes.Names.ContainsKey).ToHashSet(StringComparer.Ordinal);
        if (!scopes.Contains(GoogleScopes.Activity))
            scopes.Remove(GoogleScopes.Location);
        return scopes.Order().ToArray();
    }

    internal GoogleGrant? FromSignIn(OpenIdConnectMessage tokens, GoogleGrant? previous)
    {
        var refresh = tokens.RefreshToken ?? previous?.RefreshToken;
        if (string.IsNullOrEmpty(tokens.AccessToken) || string.IsNullOrEmpty(refresh))
            return null;
        var lifetime = int.TryParse(tokens.ExpiresIn, out var seconds) ? seconds : 0;
        return new(tokens.AccessToken, refresh, clock.GetUtcNow().AddSeconds(lifetime), ReadScopes(tokens.Scope));
    }

    internal async Task<GoogleGrant> RefreshAsync(GoogleGrant grant, CancellationToken ct, Action? retrying = null)
    {
        using var client = http.CreateClient("oauth");
        using var response = await GoogleRequests.SendAsync(client, () => new HttpRequestMessage(HttpMethod.Post, "token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["client_id"] = settings.ClientId!,
                ["client_secret"] = settings.ClientSecret!,
                ["refresh_token"] = grant.RefreshToken,
                ["grant_type"] = "refresh_token"
            })
        }, ct, retrying);
        JsonElement result;
        try { result = await response.Content.ReadFromJsonAsync<JsonElement>(ct); }
        catch (JsonException) when (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException("Google token refresh failed.", null, response.StatusCode);
        }
        if (!response.IsSuccessStatusCode && result.ValueKind == JsonValueKind.Object &&
            result.TryGetProperty("error", out var error) && error.ValueKind == JsonValueKind.String &&
            error.GetString() == "invalid_grant")
            throw new ReconnectException(response.StatusCode);
        response.EnsureSuccessStatusCode();
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("access_token", out var access) ||
            access.ValueKind != JsonValueKind.String || access.GetString() is not { Length: > 0 } token ||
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
