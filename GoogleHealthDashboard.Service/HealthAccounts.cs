using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace GoogleHealthDashboard;

internal sealed class HealthAccounts(
    AccountStore store, GoogleTokens tokens, IHttpClientFactory http, DashboardSettings settings, TimeProvider clock)
{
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
            connected = account != null,
            reconnectRequired = account?.ReconnectRequired ?? false,
            grants = account?.Grant.Scopes.Select(s => GoogleScopes.Names[s]) ?? [],
            lastSyncedAt = account?.LastSyncedAt,
            syncError = notice ?? account?.SyncError,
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
            var account = previous != null && previous.TimeZone == zone && previous.Grant.Scopes.SequenceEqual(grant.Scopes)
                ? previous with { Grant = grant, Email = user.Email, ReconnectRequired = false, SyncError = null }
                : new HealthAccount(grant, user.Email, zone, []);
            store.Save(user.Owner, account);
            return "connected";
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
            return await tokens.RevokeAsync(account.Grant.RefreshToken);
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
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(60));
            try
            {
                var refresh = account.Grant.ExpiresAt <= now.AddMinutes(2);
                if (refresh)
                    account = await RefreshAsync(owner, account, timeout.Token);
                try
                {
                    account = await FetchAsync(account, scheduled, timeout.Token);
                }
                catch (HttpRequestException e) when (!refresh && e.StatusCode == HttpStatusCode.Unauthorized)
                {
                    account = await RefreshAsync(owner, account, timeout.Token);
                    account = await FetchAsync(account, scheduled, timeout.Token);
                }
            }
            catch (Exception e) when (e is GoogleTokens.ReconnectException or HttpRequestException or
                InvalidDataException or JsonException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                var reconnect = e is GoogleTokens.ReconnectException or HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };
                var error = e switch
                {
                    _ when reconnect => "Google access expired. Reconnect Google Health to resume syncing.",
                    HttpRequestException { StatusCode: HttpStatusCode.Forbidden } =>
                        "Google denied a read. Check the enabled Health API and granted permissions.",
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                        "Google's request limit was reached. Try syncing later.",
                    _ => "Google Health could not sync. Please try again later."
                };
                account = account with { ReconnectRequired = reconnect, SyncError = error };
            }
            store.Save(owner, account with { LastAttempt = now });
        }
        finally { gate.Release(); }
    }

    private async Task<HealthAccount> RefreshAsync(string owner, HealthAccount account, CancellationToken ct)
    {
        var grant = await tokens.RefreshAsync(account.Grant, ct);
        var updated = account.Grant.Scopes.SequenceEqual(grant.Scopes)
            ? account with { Grant = grant }
            : new HealthAccount(grant, account.Email, account.TimeZone, []);
        // A rotated refresh token must survive even if the following data read fails.
        store.Save(owner, updated);
        return updated;
    }

    private async Task<HealthAccount> FetchAsync(HealthAccount account, bool scheduled, CancellationToken ct)
    {
        var today = Today(account.TimeZone);
        var start = today.AddDays(-89);
        var from = scheduled && account.LastSyncedAt > clock.GetUtcNow().AddDays(-6) ? today.AddDays(-6) : start;
        using var client = http.CreateClient("health");
        var fresh = await new GoogleHealthClient(client).ReadAsync(account.Grant.AccessToken,
            account.Grant.Scopes.ToHashSet(StringComparer.Ordinal), from, today, ct);
        var days = account.Days.Where(d => d.Date >= start && d.Date < from).Concat(fresh).OrderBy(d => d.Date).ToArray();
        return account with { Days = days, LastSyncedAt = clock.GetUtcNow(), SyncError = null };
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
