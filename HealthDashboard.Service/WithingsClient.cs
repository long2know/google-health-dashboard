using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace HealthDashboard;

internal sealed record WithingsGrant(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, string UserId)
{
    public override string ToString() => "WithingsGrant { [redacted] }";
}

internal sealed record WithingsMeasurement(string GroupId, DateTimeOffset At, double? Systolic, double? Diastolic,
    double? BoneMassKg, double? BodyWaterKg, double? WeightKg = null, WithingsDetails? Details = null);

internal sealed class WithingsException(string reason, bool reconnectRequired = false)
    : Exception($"Withings request failed: {reason}.")
{
    internal const string AccessExpired = "ACCESS_TOKEN_EXPIRED";
    internal string Reason { get; } = reason;
    internal bool ReconnectRequired { get; } = reconnectRequired;
}

internal sealed class WithingsClient(HttpClient http, string clientId, string clientSecret, TimeProvider clock)
{
    private const string Scope = "user.metrics";
    private const int MaxPages = 100, MaxBytes = 4 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new() { AllowDuplicateProperties = false };
    private string requestedTypes = WithingsMetrics.Types;
    internal bool CoreOnly => requestedTypes == WithingsMetrics.CoreTypes;

    internal string AuthorizationUrl(string redirectUri, string state) =>
        QueryHelpers.AddQueryString("https://account.withings.com/oauth2_user/authorize2", new Dictionary<string, string?>
        {
            ["response_type"] = "code", ["client_id"] = clientId, ["scope"] = Scope,
            ["redirect_uri"] = redirectUri, ["state"] = state
        });

    internal Task<WithingsGrant> ExchangeAsync(string code, string redirectUri, CancellationToken ct) =>
        RequestTokenAsync(new()
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = redirectUri
        }, null, ct);

    internal Task<WithingsGrant> RefreshAsync(WithingsGrant grant, CancellationToken ct) =>
        RequestTokenAsync(new()
        {
            ["grant_type"] = "refresh_token", ["refresh_token"] = grant.RefreshToken
        }, grant.UserId, ct);

    private async Task<WithingsGrant> RequestTokenAsync(Dictionary<string, string> form, string? userId, CancellationToken ct)
    {
        form["action"] = "requesttoken";
        form["client_id"] = clientId;
        form["client_secret"] = clientSecret;
        var body = await PostAsync("v2/oauth2", form, ct);
        var refresh = Text(body, "refresh_token");
        if (Text(body, "access_token") is not { Length: > 0 } access || access.Any(c => c is <= ' ' or >= '\x7f') ||
            string.IsNullOrWhiteSpace(refresh) ||
            Number(body, "expires_in") is not long seconds || seconds is <= 0 or > int.MaxValue ||
            Number(body, "userid") is not long id || id <= 0 ||
            Field(body, "token_type").ValueKind != JsonValueKind.Undefined &&
                !string.Equals(Text(body, "token_type"), "Bearer", StringComparison.OrdinalIgnoreCase))
            throw new WithingsException("INVALID_RESPONSE");
        if (Field(body, "scope").ValueKind != JsonValueKind.Undefined &&
            Text(body, "scope")?.Split([',', ' '], StringSplitOptions.TrimEntries).Contains(Scope) != true)
            throw new WithingsException("MISSING_SCOPE", true);
        var owner = id.ToString(CultureInfo.InvariantCulture);
        if (userId != null && owner != userId)
            throw new WithingsException("USER_MISMATCH", true);
        return new(access, refresh, clock.GetUtcNow().AddSeconds(seconds), owner);
    }

    internal async Task RevokeAsync(WithingsGrant grant, CancellationToken ct)
    {
        // OAuth2 revoke uses a signed user ID, not a bearer token, even after access expires.
        var timestamp = clock.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var body = await PostAsync("v2/signature", new()
        {
            ["action"] = "getnonce", ["client_id"] = clientId, ["timestamp"] = timestamp,
            ["signature"] = Sign("getnonce", timestamp)
        }, ct);
        if (Text(body, "nonce") is not { Length: > 0 } nonce)
            throw new WithingsException("INVALID_RESPONSE");
        await PostAsync("v2/oauth2", new()
        {
            ["action"] = "revoke", ["client_id"] = clientId, ["nonce"] = nonce,
            ["signature"] = Sign("revoke", nonce), ["userid"] = grant.UserId
        }, ct);
    }

    private string Sign(string action, string value) => Convert.ToHexStringLower(HMACSHA256.HashData(
        Encoding.UTF8.GetBytes(clientSecret), Encoding.UTF8.GetBytes($"{action},{clientId},{value}")));

    internal async Task<IReadOnlyList<WithingsMeasurement>> ReadAsync(WithingsGrant grant, DateTimeOffset from,
        DateTimeOffset until, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        // Withings reports whole Unix seconds. Keep only instants in [from, until), independent of the device zone.
        var first = CeilingSecond(from);
        var last = CeilingSecond(until) - 1;
        if (first > last) return [];
        var form = new Dictionary<string, string>
        {
            ["action"] = "getmeas", ["meastypes"] = requestedTypes, ["category"] = "1",
            ["startdate"] = first.ToString(CultureInfo.InvariantCulture),
            ["enddate"] = last.ToString(CultureInfo.InvariantCulture)
        };
        var results = new Dictionary<string, (long Modified, WithingsMeasurement Reading)>();
        long offset = 0;
        for (var page = 1; ; page++)
        {
            if (grant.ExpiresAt <= clock.GetUtcNow())
                throw new WithingsException(WithingsException.AccessExpired);
            var body = await ReadPageAsync(form, grant.AccessToken, ct);
            var groups = Field(body, "measuregrps");
            if (groups.ValueKind != JsonValueKind.Array)
                throw new WithingsException("INVALID_RESPONSE");
            foreach (var group in groups.EnumerateArray())
            {
                if (ReadGroup(group, first, last) is not { } reading) continue;
                var modified = Number(group, "modified") ?? 0;
                if (!results.TryGetValue(reading.GroupId, out var prior) || prior.Modified < modified)
                    results[reading.GroupId] = (modified, reading);
            }
            var more = Field(body, "more").ValueKind;
            if (more is JsonValueKind.Undefined or JsonValueKind.False || Number(body, "more") == 0) break;
            if (more != JsonValueKind.True && Number(body, "more") != 1 || page >= MaxPages ||
                Number(body, "offset") is not long next || next <= offset)
                throw new WithingsException("INVALID_RESPONSE");
            offset = next;
            form["offset"] = offset.ToString(CultureInfo.InvariantCulture);
        }
        return results.Values.Select(x => x.Reading).OrderBy(x => x.At).ThenBy(x => x.GroupId, StringComparer.Ordinal).ToArray();
    }

    private async Task<JsonElement> ReadPageAsync(Dictionary<string, string> form, string token, CancellationToken ct)
    {
        // Keep the same filter throughout pagination. Never replace a partial window with a narrower result.
        while (true)
        {
            try { return await PostAsync("measure", form, ct, token); }
            catch (WithingsException e) when (!form.ContainsKey("offset") && !CoreOnly)
            {
                if (requestedTypes == WithingsMetrics.Types && e.Reason is "INVALID_PARAMETERS" or "API_ERROR" or "MISSING_SCOPE")
                    requestedTypes = WithingsMetrics.StandardTypes;
                else if (e.Reason == "MISSING_SCOPE")
                    requestedTypes = WithingsMetrics.CoreTypes;
                else throw;
                form["meastypes"] = requestedTypes;
            }
        }
    }

    private static long CeilingSecond(DateTimeOffset time) =>
        time.ToUnixTimeSeconds() + (time.Ticks % TimeSpan.TicksPerSecond == 0 ? 0 : 1);

    private static WithingsMeasurement? ReadGroup(JsonElement group, long first, long last)
    {
        if (Number(group, "grpid") is not long id || id <= 0 ||
            Number(group, "date") is not long time || time < first || time > last ||
            Number(group, "category") is not (null or 1) ||
            Field(group, "measures") is not { ValueKind: JsonValueKind.Array } measures) return null;

        double? systolic = null, diastolic = null, bone = null, water = null, weight = null;
        var values = new Dictionary<string, double>(StringComparer.Ordinal);
        var segments = new List<WithingsSegment>();
        foreach (var measure in measures.EnumerateArray())
        {
            if (Number(measure, "value") is not long raw || Number(measure, "unit") is not long unit || unit is < -9 or > 9 ||
                Number(measure, "type") is not long code || code is < 1 or > int.MaxValue ||
                !WithingsMetrics.Fields.TryGetValue((int)code, out var field)) continue;
            var value = raw * Math.Pow(10, unit);
            if (!WithingsMetrics.Valid((int)code, value)) continue;
            switch (code)
            {
                case 1: weight = value; break;
                case 9: diastolic = value; break;
                case 10: systolic = value; break;
                case 77: water = value; break;
                case 88: bone = value; break;
                case 173 or 174 or 175:
                    var position = Number(measure, "position");
                    segments.Add(new(position is >= 0 and <= int.MaxValue ? (int)position : null, field, value));
                    break;
                default: values[field] = code == 4 ? value * 100 : value; break;
            }
        }
        if (systolic == null && diastolic == null && bone == null && water == null && weight == null &&
            values.Count == 0 && segments.Count == 0) return null;
        var model = Text(group, "model")?.Trim();
        if (model is not { Length: > 0 and <= 48 } || model.Any(c => !char.IsAsciiLetterOrDigit(c) && c is not (' ' or '+' or '-' or '.')))
            model = null;
        var attribution = Number(group, "attrib") is long codeValue and (0 or 1 or 2 or 4 or 5 or 7 or 8 or 15)
            ? (int?)codeValue : null;
        var details = model != null || attribution != null || values.Count > 0 || segments.Count > 0
            ? new WithingsDetails(values, [.. segments], model, attribution) : null;
        return new(id.ToString(CultureInfo.InvariantCulture), DateTimeOffset.FromUnixTimeSeconds(time),
            systolic, diastolic, bone, water, weight, details);
    }

    private async Task<JsonElement> PostAsync(string path, Dictionary<string, string> form, CancellationToken ct,
        string? accessToken = null)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(form) };
            if (accessToken != null)
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(http.Timeout);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            await response.Content.LoadIntoBufferAsync(MaxBytes, timeout.Token);
            using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
            JsonElement root;
            try { root = await JsonSerializer.DeserializeAsync<JsonElement>(stream, Json, timeout.Token); }
            catch (JsonException) { root = default; }
            var status = Number(root, "status");
            var body = Field(root, "body");
            if (!response.IsSuccessStatusCode || status != 0)
                throw Failure(form.GetValueOrDefault("grant_type", form["action"]), response.StatusCode, status,
                    Text(root, "error") ?? Text(body, "error"));
            return body;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new WithingsException("TIMEOUT"); }
        catch (Exception e) when (e is HttpRequestException or IOException) { throw new WithingsException("NETWORK_ERROR"); }
        catch (FormatException) { throw new WithingsException("INVALID_RESPONSE"); }
    }

    // Status is independent of HTTP success. Never propagate provider text, response bodies or request exceptions.
    private static WithingsException Failure(string operation, HttpStatusCode httpStatus, long? status, string? error)
    {
        if (httpStatus == HttpStatusCode.TooManyRequests || status is 429 or 601)
            return new("RATE_LIMIT_EXCEEDED");
        if (httpStatus is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout || status == 522)
            return new("TIMEOUT");
        if ((int)httpStatus >= 500) return new("HTTP_ERROR");
        if (error == "invalid_client" || status == 342) return new("INVALID_CLIENT");
        if (error is "insufficient_scope" or "invalid_scope") return new("MISSING_SCOPE", true);
        if (httpStatus == HttpStatusCode.Unauthorized || status is 100 or 101 or 102 or 200 or 343 or 401 ||
            error is "invalid_grant" or "invalid_token" || operation == "authorization_code" && status == 304)
            return operation switch
            {
                "getmeas" => new(WithingsException.AccessExpired),
                "refresh_token" => new("REFRESH_TOKEN_INVALID", true),
                "authorization_code" => new("AUTHORIZATION_CODE_INVALID", true),
                _ => new("API_ERROR")
            };
        if (operation == "getmeas" && (httpStatus == HttpStatusCode.Forbidden || status is 214 or 403 or 2553 or 2555))
            return new("MISSING_SCOPE", true);
        if (operation == "getmeas" && httpStatus is HttpStatusCode.BadRequest or HttpStatusCode.UnprocessableEntity)
            return new("INVALID_PARAMETERS");
        if ((int)httpStatus is < 200 or >= 300) return new("HTTP_ERROR");
        return new(status == null ? "INVALID_RESPONSE" : "API_ERROR");
    }

    private static JsonElement Field(JsonElement obj, string name) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) ? value : default;

    private static string? Text(JsonElement obj, string name) =>
        Field(obj, name) is { ValueKind: JsonValueKind.String } value ? value.GetString() : null;

    private static long? Number(JsonElement obj, string name) => Field(obj, name) switch
    {
        { ValueKind: JsonValueKind.Number } n when n.TryGetInt64(out var value) => value,
        { ValueKind: JsonValueKind.String } s when long.TryParse(s.GetString(), NumberStyles.AllowLeadingSign,
            CultureInfo.InvariantCulture, out var value) => value,
        _ => null
    };
}
