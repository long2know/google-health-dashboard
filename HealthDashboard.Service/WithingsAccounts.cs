using System.Security.Cryptography;
using System.Text.Json;

namespace HealthDashboard;

internal sealed record WithingsPending(string State, DateTimeOffset ExpiresAt);

internal sealed record WithingsConnection(WithingsGrant Grant, SyncRange[] Coverage,
    DateTimeOffset? LastAttempt = null, DateTimeOffset? LastSyncedAt = null,
    string? Error = null, bool ReconnectRequired = false, bool CoverageIncludesComposition = false,
    int? HistoryDays = null, bool CoreOnly = false, DateOnly? HistoryFrom = null);

internal sealed record WithingsReading(DateTimeOffset At, double? Systolic, double? Diastolic,
    double? BoneMassKg, double? BodyWaterKg, double? WeightKg = null, WithingsDetails? Details = null);

internal sealed partial record HealthDay
{
    public WithingsReading[]? Withings { get; init; }
}

internal sealed partial class HealthAccounts
{
    private object WithingsView(HealthAccount? account, DateOnly today)
    {
        var source = account?.Withings;
        var historyDays = account?.WithingsHistory(today).Days ?? DefaultDays;
        var range = SyncRange.Progress(source?.CoverageIncludesComposition == true ? source.Coverage : null, today, historyDays);
        return new
        {
            configured = settings.WithingsConfigured,
            connected = source != null,
            redirectUri = settings.WithingsRedirectUri,
            reconnectRequired = source?.ReconnectRequired ?? false,
            coreOnly = source?.CoreOnly ?? false,
            lastSyncedAt = source?.LastSyncedAt,
            error = source?.Error,
            historyDays,
            followsGoogle = source?.HistoryDays == null,
            checkedDays = range.Checked,
            from = range.From,
            through = range.Through
        };
    }

    private WithingsClient WithingsApi(HttpClient client) =>
        new(client, settings.WithingsClientId!, settings.WithingsClientSecret!, clock);

    internal async Task<(string State, string Url)?> StartWithingsAsync(string owner, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account == null) return null;
            var pending = new WithingsPending(RandomNumberGenerator.GetHexString(48), clock.GetUtcNow() + WithingsEndpoints.Lifetime);
            using var client = http.CreateClient("withings");
            var url = WithingsApi(client).AuthorizationUrl(settings.WithingsRedirectUri, pending.State);
            store.SaveMetadata(owner, account with { PendingWithings = pending });
            return (pending.State, url);
        }
        finally { gate.Release(); }
    }

    internal async Task<string> FinishWithingsAsync(string owner, string state, string? code, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account?.PendingWithings is not { } pending || pending.State != state || pending.ExpiresAt <= clock.GetUtcNow())
                return "withings-failed";
            account = account with { PendingWithings = null };
            store.SaveMetadata(owner, account);
            if (string.IsNullOrWhiteSpace(code) || code.Length > 2048) return "withings-denied";

            using var client = http.CreateClient("withings");
            var grant = await WithingsApi(client).ExchangeAsync(code, settings.WithingsRedirectUri, ct);
            if (account.Withings is { } previous && previous.Grant.UserId == grant.UserId)
                store.SaveMetadata(owner, account with
                {
                    Withings = previous with { Grant = grant, Error = null, ReconnectRequired = false, LastAttempt = null }
                });
            else
                ReplaceWithings(owner, account, new WithingsConnection(grant, []));
            return "withings-connected";
        }
        catch (Exception e) when (WithingsFailure(e))
        {
            ct.ThrowIfCancellationRequested();
            return "withings-failed";
        }
        finally { gate.Release(); }
    }

    private static bool WithingsFailure(Exception e) => e is WithingsException or HttpRequestException or
        InvalidDataException or JsonException or OperationCanceledException;

    private void ReplaceWithings(string owner, HealthAccount account, WithingsConnection? next)
    {
        store.SaveMeasurements(owner, account with { Withings = next, PendingWithings = null },
            new(DateOnly.MinValue, DateOnly.MaxValue), []);
    }

    internal async Task DisconnectWithingsAsync(string owner, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            if (store.ReadMetadata(owner) is not { } account) return;
            ReplaceWithings(owner, account, null);
            await RevokeWithingsAsync(account.Withings);
        }
        finally { gate.Release(); }
    }

    private async Task RevokeWithingsAsync(WithingsConnection? connection)
    {
        if (connection == null || !settings.WithingsConfigured) return;
        using var client = http.CreateClient("withings");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try { await WithingsApi(client).RevokeAsync(connection.Grant, timeout.Token); }
        catch (Exception e) when (WithingsFailure(e))
        {
            logger.LogWarning("Withings authorization revocation failed after local data deletion.");
        }
    }

    internal bool CanSyncWithings(string owner) =>
        settings.WithingsConfigured && store.ReadMetadata(owner)?.Withings is { ReconnectRequired: false };

    internal async Task SyncWithingsAsync(string owner, bool scheduled, CancellationToken ct, SourceSyncRequest? request = null,
        Guid? runId = null)
    {
        if (!settings.WithingsConfigured) return;
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account?.Withings is not { ReconnectRequired: false } source || !settings.Allows(account.Email)) return;
            var now = clock.GetUtcNow();
            if (scheduled && (settings.SyncMinutes == 0 || Stopped(account, "withings") ||
                source.LastAttempt > now.AddMinutes(-settings.SyncMinutes))) return;
            var today = Today(account.TimeZone);
            if (request?.ChangesRange == true || source is { HistoryDays: not null, HistoryFrom: null })
            {
                var selected = request?.ChangesRange == true ? request.Range(today) : account.WithingsHistory(today);
                source = source with { HistoryDays = selected?.Days, HistoryFrom = selected?.From };
                account = account with { Withings = source };
            }
            using var client = http.CreateClient("withings");
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(settings.SyncTimeoutSeconds));
            var api = WithingsApi(client);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(account.TimeZone);
            var history = account.WithingsHistory(today);
            if (request?.RestartHistory == true)
            {
                source = source with { Coverage = history.Exclude(source.Coverage) };
                account = account with { Withings = source };
            }
            account = BeginRun(account, runId, "withings", scheduled, request, history);
            store.SaveMetadata(owner, account);
            var range = request?.ResumeHistory == true && source.CoverageIncludesComposition
                ? history.LatestGap(source.Coverage, 90) : new SyncRange(today.AddDays(1 - Math.Min(3, history.Days)), today);
            var renewed = false;
            try
            {
                if (source.Grant.ExpiresAt <= now.AddMinutes(2)) await RenewAsync();
                while (range != null)
                {
                    IReadOnlyList<WithingsMeasurement>? readings;
                    var first = GoogleHealthClient.MidnightUtc(range.From, zone);
                    var until = GoogleHealthClient.MidnightUtc(range.Through.AddDays(1), zone);
                    gate.Release();
                    try
                    {
                        readings = await api.ReadAsync(source.Grant, first, until, timeout.Token);
                    }
                    catch (WithingsException e) when (!renewed && e.Reason == WithingsException.AccessExpired)
                    {
                        readings = null;
                    }
                    finally
                    {
                        await gate.WaitAsync(CancellationToken.None);
                        account = store.ReadMetadata(owner);
                    }
                    if (account?.Withings?.Grant != source.Grant || account.TimeZone != zone.Id) return;
                    ct.ThrowIfCancellationRequested();
                    if (readings == null)
                    {
                        await RenewAsync();
                        continue;
                    }
                    // Backfill on upgrade or expanded access. Earlier windows stay readable until replaced.
                    var covered = source.CoverageIncludesComposition && (!source.CoreOnly || api.CoreOnly);
                    var updated = source with
                    {
                        Coverage = range.Include(covered ? source.Coverage : []),
                        CoreOnly = api.CoreOnly,
                        CoverageIncludesComposition = true
                    };
                    SaveWithingsWindow(owner, account with { Withings = updated }, range, readings, zone);
                    source = updated;
                    range = history.LatestGap(source.Coverage, 90);
                }
                source = source with { Error = null, LastSyncedAt = clock.GetUtcNow() };
            }
            catch (Exception e) when (WithingsFailure(e))
            {
                ct.ThrowIfCancellationRequested();
                if (account?.Withings?.Grant != source.Grant || account.TimeZone != zone.Id) return;
                var reconnect = e is WithingsException { ReconnectRequired: true } or WithingsException { Reason: WithingsException.AccessExpired };
                var reason = (e as WithingsException)?.Reason ?? (e is OperationCanceledException ? "TIMEOUT" : "REQUEST_FAILED");
                logger.LogWarning("Withings sync failed: {Reason}", reason);
                source = source with
                {
                    ReconnectRequired = reconnect,
                    Error = reconnect ? "Reconnect Withings in Profile to resume syncing."
                        : $"Withings sync failed ({reason}). Saved readings were kept."
                };
            }
            store.SaveMetadata(owner, account with { Withings = source with { LastAttempt = clock.GetUtcNow() } });

            async Task RenewAsync()
            {
                var grant = await api.RefreshAsync(source.Grant, timeout.Token);
                source = source with { Grant = grant };
                account = account with { Withings = source };
                store.SaveMetadata(owner, account);
                renewed = true;
            }
        }
        finally { gate.Release(); }
    }

    private void SaveWithingsWindow(string owner, HealthAccount account, SyncRange range,
        IReadOnlyList<WithingsMeasurement> measurements, TimeZoneInfo zone)
    {
        var readings = measurements.Select(m => new WithingsReading(TimeZoneInfo.ConvertTime(m.At, zone),
                m.Systolic, m.Diastolic, m.BoneMassKg, m.BodyWaterKg, m.WeightKg, m.Details))
            .GroupBy(m => DateOnly.FromDateTime(m.At.DateTime))
            .Where(group => group.Key >= range.From && group.Key <= range.Through)
            .ToDictionary(group => group.Key.DayNumber, group => group.OrderBy(m => m.At).ToArray());
        store.SaveMeasurements(owner, account, range, readings);
    }
}
