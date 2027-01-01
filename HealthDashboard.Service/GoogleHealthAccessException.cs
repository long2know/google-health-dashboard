using System.Net;
using System.Text.Json;

namespace HealthDashboard;

internal sealed class GoogleHealthAccessException(HttpStatusCode? status, string operation, string reason, string? errorType = null)
    : HttpRequestException($"Google Health {operation}: {reason}.", null, status)
{
    internal string Operation { get; } = operation;
    internal string Reason { get; } = reason;
    internal string? ErrorType { get; } = errorType;
    internal bool Global => Reason is "SERVICE_DISABLED" or "ACCOUNT_NOT_LINKED" or "DISALLOWED_OAUTH_SCOPES"
        or "API_PRIVATE_PREVIEW_ACCESS_DENIED" or "RATE_LIMIT_EXCEEDED";

    internal string? Action => Reason switch
    {
        "SERVICE_DISABLED" => "enable-api",
        "ACCOUNT_NOT_LINKED" => "link-account",
        "MISSING_OAUTH_SCOPE" or "DISALLOWED_OAUTH_SCOPES" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT" => "reconnect",
        _ => null
    };

    internal string Guidance => Reason switch
    {
        "SERVICE_DISABLED" => "Enable Google Health API (health.googleapis.com) in the Cloud project that owns this OAuth client. Wait a few minutes, then sync again.",
        "ACCOUNT_NOT_LINKED" => "Sign in to the Google Health mobile app with this same personal Google account. Finish setting up Health or migrating Fitbit, then sync again.",
        "MISSING_OAUTH_SCOPE" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT" => "Reconnect Google Health and grant read access to the affected categories.",
        "DISALLOWED_OAUTH_SCOPES" => "Google rejected the combination of permissions. Reconnect using a Google OAuth client dedicated to Health.",
        "API_PRIVATE_PREVIEW_ACCESS_DENIED" => "Google reports that this account is not eligible for the requested feature.",
        "RATE_LIMIT_EXCEEDED" => "Google's request limit was reached. Try syncing later.",
        "TIMEOUT" => "A Google request timed out. Previously synced readings were kept.",
        "SYNC_DEADLINE" => "The overall sync time limit was reached. Completed reads were saved and remaining readings were kept.",
        "NETWORK_ERROR" or "HTTP_ERROR" => "Google Health was temporarily unavailable. Previously synced readings were kept.",
        "UNAVAILABLE_STREAM" => "Google did not accept this data request. Other supported metrics can still sync.",
        "INVALID_RESPONSE" => "This metric returned an unexpected format. Check Sync history and try again later.",
        "READ_FAILED" => "This metric could not be processed. Its saved readings were kept. Check the server log for the error type.",
        _ => "Check that the same personal account is active in the Google Health mobile app and that Google Health API is enabled for this OAuth client."
    };

    internal static async Task EnsureSuccessAsync(HttpResponseMessage response, string operation, CancellationToken ct)
    {
        if (response.IsSuccessStatusCode)
            return;
        var status = response.StatusCode;
        if (status is HttpStatusCode.Forbidden or HttpStatusCode.BadRequest or HttpStatusCode.PreconditionFailed)
        {
            var reason = await ReadReasonAsync(response.Content, ct);
            if (status == HttpStatusCode.Forbidden || reason == "ACCOUNT_NOT_LINKED")
                throw new GoogleHealthAccessException(status, operation, reason ?? "PERMISSION_DENIED");
        }
        throw new HttpRequestException("Google Health request failed.", null, status);
    }

    // Only report known codes. Google's free text and metadata can contain identifiers and request values.
    private static async Task<string?> ReadReasonAsync(HttpContent content, CancellationToken ct)
    {
        if (content.Headers.ContentLength > 65536)
            return null;
        try
        {
            using var json = await JsonDocument.ParseAsync(await content.ReadAsStreamAsync(ct), cancellationToken: ct);
            if (json.RootElement.ValueKind != JsonValueKind.Object ||
                !json.RootElement.TryGetProperty("error", out var error) || error.ValueKind != JsonValueKind.Object)
                return null;
            foreach (var field in new[] { "details", "errors" })
            {
                if (!error.TryGetProperty(field, out var entries) || entries.ValueKind != JsonValueKind.Array)
                    continue;
                foreach (var entry in entries.EnumerateArray())
                {
                    if (entry.ValueKind != JsonValueKind.Object || !entry.TryGetProperty("reason", out var value)
                        || value.ValueKind != JsonValueKind.String)
                        continue;
                    var code = value.GetString();
                    switch (code)
                    {
                        case "SERVICE_DISABLED" or "ACCOUNT_NOT_LINKED" or "MISSING_OAUTH_SCOPE" or
                            "DISALLOWED_OAUTH_SCOPES" or "ACCESS_TOKEN_SCOPE_INSUFFICIENT" or
                            "RESOURCE_PERMISSION_DENIED" or "API_PRIVATE_PREVIEW_ACCESS_DENIED" or
                            "DATA_ACCESS_DENIED" or "RATE_LIMIT_EXCEEDED":
                            return code;
                        case "accessNotConfigured": return "SERVICE_DISABLED";
                        case "insufficientPermissions": return "ACCESS_TOKEN_SCOPE_INSUFFICIENT";
                        case "rateLimitExceeded" or "userRateLimitExceeded": return "RATE_LIMIT_EXCEEDED";
                    }
                }
            }
            if (error.TryGetProperty("message", out var message) && message.ValueKind == JsonValueKind.String)
            {
                var text = message.GetString()!;
                if (text.Contains("has not been used in project", StringComparison.OrdinalIgnoreCase) &&
                    text.Contains("or it is disabled", StringComparison.OrdinalIgnoreCase))
                    return "SERVICE_DISABLED";
                if (text.Contains("disallowed OAuth scope", StringComparison.OrdinalIgnoreCase))
                    return "DISALLOWED_OAUTH_SCOPES";
                if (text.Contains("not linked to Google Health", StringComparison.OrdinalIgnoreCase) ||
                    text.Contains("Could not mint UberMint from GaiaMint", StringComparison.OrdinalIgnoreCase))
                    return "ACCOUNT_NOT_LINKED";
                if (text.Contains("insufficient authentication scopes", StringComparison.OrdinalIgnoreCase))
                    return "ACCESS_TOKEN_SCOPE_INSUFFICIENT";
            }
        }
        catch (JsonException) { }
        return null;
    }
}
