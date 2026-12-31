using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace GoogleHealthDashboard;

internal sealed class HealthAccounts(
    AccountStore store, GoogleTokens tokens, IHttpClientFactory http, DashboardSettings settings, TimeProvider clock,
    ILogger<HealthAccounts> logger)
{
    private const int HistoryLimit = 20;
    internal static readonly string Version = typeof(HealthAccounts).Assembly.GetName().Version!.ToString(3);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    private SemaphoreSlim Gate(string owner) => locks.GetOrAdd(owner, _ => new SemaphoreSlim(1, 1));

    private DateOnly Today(string zone) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);

    internal object View(DashboardUser? user, string? notice = null)
    {
        var account = user == null ? null : store.Read(user.Owner);
        var zone = account?.TimeZone ?? "UTC";
        var today = Today(zone);
        return new
        {
            signedIn = user != null,
            userName = user?.Email ?? "",
            version = Version,
            configured = settings.Configured,
            redirectUri = settings.RedirectUri,
            connected = account != null && account.SyncAction != "link-account",
            reconnectRequired = account?.ReconnectRequired ?? false,
            grants = account?.Grant.Scopes.Select(s => GoogleScopes.Names[s]) ?? [],
            lastSyncedAt = account?.LastSyncedAt,
            syncError = notice ?? account?.SyncError,
            syncAction = account?.SyncAction,
            partialSync = account?.SyncHistory?.FirstOrDefault()?.Outcome == "partial",
            syncHistory = account?.SyncHistory ?? [],
            layout = account?.Layout,
            androidDays = account?.AndroidDays?.Where(row => row.Date > today.AddDays(-90) && row.Date <= today) ?? [],
            today,
            timeZone = zone,
            days = account?.Days.Where(day => day.Date > today.AddDays(-90) && day.Date <= today) ?? []
        };
    }

    internal async Task<string> LinkAsync(DashboardUser user, string zone, OpenIdConnectMessage message, CancellationToken ct)
    {
        var gate = Gate(user.Owner);
        await gate.WaitAsync(ct);
        try
        {
            var previous = store.Read(user.Owner);
            if (GoogleTokens.ReadScopes(message.Scope).Length == 0)
            {
                store.Delete(user.Owner);
                return "no-scopes";
            }
            var grant = tokens.FromSignIn(message, previous is { ReconnectRequired: false } ? previous.Grant : null);
            if (grant == null)
                return "expired";
            var account = previous != null && previous.TimeZone == zone && previous.Grant.Scopes.All(grant.Scopes.Contains)
                ? previous with { Grant = grant, Email = user.Email, ReconnectRequired = false, SyncError = null, SyncAction = null }
                : new HealthAccount(grant, user.Email, zone, [], SyncHistory: previous?.SyncHistory,
                    Layout: previous?.Layout, AndroidDays: previous?.AndroidDays);
            store.Save(user.Owner, account);
            return "connected";
        }
        finally { gate.Release(); }
    }

    internal async Task<bool> UpdateDashboardAsync(string owner, DashboardLayout? layout, AndroidReadings? readings, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.Read(owner);
            if (account == null) return false;
            if (readings != null)
            {
                var today = Today(account.TimeZone);
                if (readings.Date <= today.AddDays(-90) || readings.Date > today) return false;
                var entries = (account.AndroidDays ?? []).Where(row => row.Date != readings.Date && row.Date > today.AddDays(-90)).ToList();
                if (readings.Values.Count > 0) entries.Add(readings);
                account = account with { AndroidDays = entries };
            }
            store.Save(owner, account with { Layout = layout ?? account.Layout });
            return true;
        }
        finally { gate.Release(); }
    }

    internal async Task<bool> DisconnectAsync(string owner, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.Read(owner);
            if (account == null)
                return true;
            store.Delete(owner);
            var revoked = await tokens.RevokeAsync(account.Grant.RefreshToken);
            if (!revoked)
                logger.LogWarning("Google authorization revocation failed after local data deletion.");
            return revoked;
        }
        finally { gate.Release(); }
    }

    internal async Task SyncAsync(string owner, bool scheduled, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.Read(owner);
            if (account == null || account.ReconnectRequired || !settings.Allows(account.Email))
                return;
            var now = clock.GetUtcNow();
            if (scheduled && (settings.SyncMinutes == 0 || account.LastAttempt > now.AddMinutes(-settings.SyncMinutes)))
                return;
            var started = clock.GetTimestamp();
            var issues = new List<SyncIssue>();
            var outcome = "failed";
            var refreshing = false;
            using var client = http.CreateClient("health");
            var reader = new GoogleHealthClient(client);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                var renewed = account.Grant.ExpiresAt <= now.AddMinutes(2);
                if (renewed)
                    await RenewAsync();
                HealthRead read;
                try
                {
                    read = await FetchAsync(reader, account, scheduled, timeout.Token);
                }
                catch (HttpRequestException e) when (!renewed && e.StatusCode == HttpStatusCode.Unauthorized)
                {
                    await RenewAsync();
                    read = await FetchAsync(reader, account, scheduled, timeout.Token);
                }
                if (read.Denied.Count == 0)
                {
                    outcome = "success";
                    account = account with { Days = read.Days, LastSyncedAt = clock.GetUtcNow(), SyncError = null, SyncAction = null };
                }
                else
                {
                    if (read.Completed > 0)
                    {
                        outcome = "partial";
                        account = account with { Days = read.Days };
                    }
                    account = Denied(account, read.Denied, issues, outcome == "partial");
                }
            }
            catch (GoogleHealthAccessException e)
            {
                account = Denied(account, [e], issues, false);
            }
            catch (Exception e) when (e is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                var reconnect = e is GoogleTokens.ReconnectException or HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };
                var status = (int?)(e as HttpRequestException)?.StatusCode;
                var reason = e switch
                {
                    _ when reconnect => "RECONNECT_REQUIRED",
                    OperationCanceledException => "TIMEOUT",
                    InvalidDataException or JsonException => "INVALID_RESPONSE",
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "RATE_LIMIT_EXCEEDED",
                    HttpRequestException { StatusCode: null } => "NETWORK_ERROR",
                    _ => "HTTP_ERROR"
                };
                issues.Add(new SyncIssue(refreshing ? "token refresh" : reader.Operation, status, reason));
                var error = e switch
                {
                    _ when reconnect => "Google access expired. Reconnect Google Health to resume syncing.",
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                        "Google's request limit was reached. Try syncing later.",
                    _ => "Google Health could not sync. See Sync history for details and try again later."
                };
                account = account with { ReconnectRequired = reconnect, SyncError = error, SyncAction = reconnect ? "reconnect" : null };
            }
            var attempt = new SyncAttempt(now, scheduled ? "scheduled" : "manual", outcome,
                (long)clock.GetElapsedTime(started).TotalMilliseconds, issues);
            foreach (var issue in issues)
                logger.LogWarning("Health sync {Trigger} {Outcome}: {Operation}, HTTP {Status}, {Reason} ({DurationMs} ms)",
                    attempt.Trigger, outcome, issue.Operation, issue.Status, issue.Reason, attempt.DurationMs);
            var oldest = Today(account.TimeZone).AddDays(-89);
            store.Save(owner, account with
            {
                LastAttempt = now,
                SyncHistory = [attempt, .. (account.SyncHistory ?? []).Take(HistoryLimit - 1)],
                AndroidDays = account.AndroidDays?.Where(row => row.Date >= oldest).ToArray()
            });

            async Task RenewAsync()
            {
                refreshing = true;
                account = await RefreshAsync(owner, account, timeout.Token);
                refreshing = false;
            }
        }
        finally { gate.Release(); }
    }

    private static HealthAccount Denied(HealthAccount account, List<GoogleHealthAccessException> errors,
        List<SyncIssue> issues, bool partial)
    {
        issues.AddRange(errors.Select(e => new SyncIssue(e.Operation, (int?)e.StatusCode, e.Reason)));
        var primary = errors.FirstOrDefault(e => e.Action != null) ?? errors[0];
        var operations = string.Join(", ", errors.Select(e => e.Operation.Replace('-', ' ')));
        var prefix = partial ? "Partial sync. Could not update" : "Google Health could not update";
        var detail = errors.All(e => e.Reason == primary.Reason) ? primary.Reason : "see Sync history";
        var message = $"{prefix} {operations} (HTTP {(int)primary.StatusCode!}, {detail}). {primary.Guidance}";
        return account with { SyncError = message, SyncAction = primary.Action };
    }

    private async Task<HealthAccount> RefreshAsync(string owner, HealthAccount account, CancellationToken ct)
    {
        var grant = await tokens.RefreshAsync(account.Grant, ct);
        var updated = account.Grant.Scopes.SequenceEqual(grant.Scopes)
            ? account with { Grant = grant }
            : new HealthAccount(grant, account.Email, account.TimeZone, [], SyncHistory: account.SyncHistory,
                Layout: account.Layout, AndroidDays: account.AndroidDays);
        // A rotated refresh token must survive even if the following data read fails.
        store.Save(owner, updated);
        return updated;
    }

    private async Task<HealthRead> FetchAsync(GoogleHealthClient reader, HealthAccount account, bool scheduled, CancellationToken ct)
    {
        var today = Today(account.TimeZone);
        var start = today.AddDays(-89);
        var from = scheduled && account.SyncError == null && account.LastSyncedAt > clock.GetUtcNow().AddDays(-6)
            ? today.AddDays(-6) : start;
        var fresh = await reader.ReadAsync(account.Grant.AccessToken, account.Grant.Scopes.ToHashSet(StringComparer.Ordinal),
            from, today, ct, account.Days, TimeZoneInfo.FindSystemTimeZoneById(account.TimeZone));
        fresh.Days.InsertRange(0, account.Days.Where(d => d.Date >= start && d.Date < from));
        return fresh;
    }
}

internal sealed class SyncWorker(HealthAccounts accounts, AccountStore store, DashboardSettings settings,
    ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Configured || settings.SyncMinutes == 0)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            foreach (var owner in store.Owners())
            {
                try { await accounts.SyncAsync(owner, scheduled: true, stoppingToken); }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogWarning("Scheduled sync failed: {ErrorType}", e.GetType().Name);
                }
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
