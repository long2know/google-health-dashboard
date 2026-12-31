using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace GoogleHealthDashboard;

internal sealed partial class HealthAccounts(
    AccountStore store, GoogleTokens tokens, IHttpClientFactory http, DashboardSettings settings, TimeProvider clock,
    ILogger<HealthAccounts> logger)
{
    private const int HistoryLimit = 20;
    internal const int DefaultDays = 90;
    internal const int MaxDays = 7300;
    internal static readonly string Version = typeof(HealthAccounts).Assembly.GetName().Version!.ToString(3);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);

    private SemaphoreSlim Gate(string owner) => locks.GetOrAdd(owner, _ => new SemaphoreSlim(1, 1));

    private DateOnly Today(string zone) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);

    internal sealed record HistoryProgress(int Checked, int Total, int WorkoutDays, int CompleteStreams, int Streams);

    internal HistoryProgress? Progress(string owner)
    {
        var account = store.ReadMetadata(owner);
        return account == null ? null : Progress(account, Today(account.TimeZone));
    }

    private static HistoryProgress? Progress(HealthAccount? account, DateOnly today)
    {
        if (account?.Coverage is not { Count: > 0 } coverage) return null;
        var oldest = today.DayNumber + 1 - account.HistoryDays;
        int Checked(SyncRange[] ranges) => ranges.Sum(range => Math.Max(0,
            Math.Min(range.Through.DayNumber, today.DayNumber) - Math.Max(range.From.DayNumber, oldest) + 1));
        var counts = coverage.Values.Select(Checked).ToArray();
        return new(counts.Sum(), account.HistoryDays * counts.Length,
            Checked(coverage.GetValueOrDefault("exercise") ?? []), counts.Count(n => n == account.HistoryDays), counts.Length);
    }

    // Location only authorizes live TCX downloads. No cached readings depend on it.
    private static bool RetainsCachedScopes(GoogleGrant previous, GoogleGrant next) =>
        previous.Scopes.All(scope => scope == GoogleScopes.Location || next.Scopes.Contains(scope));

    private (DateOnly Date, WorkoutSummary Workout)? FindWorkout(HealthAccount account, string id)
    {
        if (!WorkoutSummary.IsId(id) || !account.Grant.Scopes.Contains(GoogleScopes.Activity)) return null;
        var today = Today(account.TimeZone);
        var oldest = today.AddDays(1 - account.HistoryDays);
        foreach (var day in account.Days)
            if (day.Date >= oldest && day.Date <= today && day.Workouts?.FirstOrDefault(w => w.Id == id) is { } workout)
                return (day.Date, workout);
        return null;
    }

    private static Dictionary<string, WorkoutLinks> LinksFor(HealthAccount? account, IEnumerable<HealthDay> days)
    {
        var result = new Dictionary<string, WorkoutLinks>();
        if (account?.WorkoutLinks is not { Count: > 0 } links || !account.Grant.Scopes.Contains(GoogleScopes.Activity))
            return result;
        foreach (var workout in days.SelectMany(day => day.Workouts ?? []))
            if (workout.Id is { } id && links.TryGetValue(id, out var saved))
                result[id] = saved;
        return result;
    }

    internal async Task<bool> SaveWorkoutLinksAsync(string owner, string id, WorkoutLinks links, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.Read(owner);
            if (account == null || FindWorkout(account, id) == null) return false;
            var updated = LinksFor(account, account.Days);
            if (links.Strava == null && links.Endurain == null) updated.Remove(id);
            else updated[id] = links;
            store.SaveMetadata(owner, account with { WorkoutLinks = updated });
            return true;
        }
        finally { gate.Release(); }
    }

    internal async Task<bool> SetEndurainAsync(string owner, EndurainConnection? connection, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account == null) return false;
            if (connection != null)
            {
                if (!account.Grant.Scopes.Contains(GoogleScopes.Activity)) return false;
                using var client = http.CreateClient("endurain");
                await new EndurainClient(client).VerifyAsync(connection, ct);
            }
            store.SaveMetadata(owner, account with { Endurain = connection });
            return true;
        }
        finally { gate.Release(); }
    }

    internal async Task<EndurainActivity?> FindEndurainAsync(string owner, string id, CancellationToken ct)
    {
        var account = store.Read(owner);
        if (account?.Endurain is not { } connection || !EndurainTransport.Allowed(connection.BaseUrl, settings) ||
            FindWorkout(account, id) is not { } entry) return null;
        using var client = http.CreateClient("endurain");
        return await new EndurainClient(client).FindAsync(connection, entry.Workout, entry.Date,
            account.WorkoutLinks?.GetValueOrDefault(id), ct);
    }

    internal async Task<object?> ReadGoogleWorkoutAsync(string owner, string id, bool telemetry, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.Read(owner);
            if (account == null || FindWorkout(account, id) is not { } entry) return null;
            var workout = entry.Workout;
            if (!telemetry && workout.HasGps == false) return new WorkoutRoute([]);
            if (account.ReconnectRequired) throw new GoogleTokens.ReconnectException();

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(30));
            using var client = http.CreateClient("health");
            if (account.Grant.ExpiresAt > clock.GetUtcNow().AddMinutes(2))
            {
                try { return await Read(account.Grant); }
                catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.Unauthorized) { }
            }
            var refreshed = await RefreshAsync(owner, account, timeout.Token);
            return await Read(refreshed.Grant);

            async Task<object> Read(GoogleGrant grant)
            {
                var location = grant.Scopes.Contains(GoogleScopes.Location);
                if (!grant.Scopes.Contains(GoogleScopes.Activity) || !telemetry && !location)
                    throw new GoogleTokens.ReconnectException();
                if (telemetry)
                    return await new GoogleHealthClient(client).ReadTelemetryAsync(grant.AccessToken, workout,
                        location, grant.Scopes.Contains(GoogleScopes.Metrics), timeout.Token);
                return await WorkoutRoute.ReadAsync(client, grant.AccessToken, id, timeout.Token);
            }
        }
        finally { gate.Release(); }
    }

    internal object View(DashboardUser? user, string? notice = null, bool syncRunning = false)
    {
        var account = user == null ? null : store.Read(user.Owner);
        var zone = account?.TimeZone ?? "UTC";
        var today = Today(zone);
        var historyDays = account?.HistoryDays ?? DefaultDays;
        var oldest = today.AddDays(1 - historyDays);
        var days = account?.Days.Where(day => day.Date >= oldest && day.Date <= today).ToArray() ?? [];
        var exercise = account?.Coverage?.GetValueOrDefault("exercise")?.LastOrDefault();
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
            syncRunning = account != null && syncRunning,
            syncHistory = account?.SyncHistory ?? [],
            historyDays,
            exerciseFrom = exercise?.Through >= oldest ? (exercise.From < oldest ? oldest : exercise.From) : (DateOnly?)null,
            exerciseThrough = exercise?.Through >= oldest ? exercise.Through : (DateOnly?)null,
            historyProgress = Progress(account, today),
            withings = WithingsView(account?.Withings),
            layout = account?.Layout,
            endurainUrl = account?.Endurain?.BaseUrl,
            androidDays = account?.AndroidDays?.Where(row => row.Date >= oldest && row.Date <= today) ?? [],
            today,
            timeZone = zone,
            days,
            workoutLinks = LinksFor(account, days)
        };
    }

    internal async Task<string> LinkAsync(DashboardUser user, string zone, OpenIdConnectMessage message, CancellationToken ct)
    {
        var gate = Gate(user.Owner);
        await gate.WaitAsync(ct);
        try
        {
            var previous = store.ReadMetadata(user.Owner);
            if (GoogleTokens.ReadScopes(message.Scope).Length == 0)
            {
                store.Delete(user.Owner);
                return "no-scopes";
            }
            var grant = tokens.FromSignIn(message, previous is { ReconnectRequired: false } ? previous.Grant : null);
            if (grant == null)
                return "expired";
            if (previous != null && previous.TimeZone == zone && RetainsCachedScopes(previous.Grant, grant))
                store.SaveMetadata(user.Owner, previous with
                {
                    Grant = grant, Email = user.Email, ReconnectRequired = false, SyncError = null, SyncAction = null
                });
            else
                store.Save(user.Owner, new HealthAccount(grant, user.Email, zone, [], SyncHistory: previous?.SyncHistory,
                    Layout: previous?.Layout, AndroidDays: previous?.AndroidDays,
                    WorkoutLinks: grant.Scopes.Contains(GoogleScopes.Activity) ? previous?.WorkoutLinks : null,
                    Endurain: previous?.Endurain, HistoryDays: previous?.HistoryDays ?? DefaultDays,
                    Withings: previous?.Withings?.ResetHistory()));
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
            var account = store.ReadMetadata(owner);
            if (account == null) return false;
            if (readings != null)
            {
                var today = Today(account.TimeZone);
                var oldest = today.AddDays(1 - account.HistoryDays);
                if (readings.Date < oldest || readings.Date > today) return false;
                var entries = (account.AndroidDays ?? []).Where(row => row.Date != readings.Date && row.Date >= oldest).ToList();
                if (readings.Values.Count > 0) entries.Add(readings);
                account = account with { AndroidDays = entries };
            }
            store.SaveMetadata(owner, account with { Layout = layout ?? account.Layout });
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
            var account = store.ReadMetadata(owner);
            if (account == null)
                return true;
            store.Delete(owner);
            await RevokeWithingsAsync(account.Withings);
            var revoked = await tokens.RevokeAsync(account.Grant.RefreshToken);
            if (!revoked)
                logger.LogWarning("Google authorization revocation failed after local data deletion.");
            return revoked;
        }
        finally { gate.Release(); }
    }

    internal async Task SyncAsync(string owner, bool scheduled, CancellationToken ct, SyncRequest? request = null)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account == null || account.ReconnectRequired || !settings.Allows(account.Email))
                return;
            var now = clock.GetUtcNow();
            if (scheduled && (settings.SyncMinutes == 0 || account.LastAttempt > now.AddMinutes(-settings.SyncMinutes)))
                return;
            var started = clock.GetTimestamp();
            if (request is { ChangesHistory: true })
            {
                var coverage = account.Coverage?.ToDictionary();
                if (request.RecheckWorkouts) coverage?.Remove("exercise");
                account = account with
                {
                    HistoryDays = Math.Max(account.HistoryDays, request.HistoryDays ?? DefaultDays),
                    Coverage = coverage
                };
                store.SaveMetadata(owner, account);
            }
            var today = Today(account.TimeZone);
            var history = new SyncRange(today.AddDays(1 - account.HistoryDays), today);
            var issues = new List<SyncIssue>();
            var failures = new List<GoogleHealthAccessException>();
            var outcome = "failed";
            var refreshing = false;
            var superseded = false;
            var retries = 0;
            var completed = new HashSet<string>(StringComparer.Ordinal);
            var historicalDates = new HashSet<DateOnly>();
            int? windowDays = null;
            void Retrying() => Interlocked.Increment(ref retries);
            using var client = http.CreateClient("health");
            using var quota = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = 100, TokensPerPeriod = 3, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
                QueueLimit = 3, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
            });
            var reader = new GoogleHealthClient(client, Retrying, quota);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(settings.SyncTimeoutSeconds));
            try
            {
                await ImportAsync();
                if (failures.Count == 0)
                {
                    outcome = "success";
                    account = account with { LastSyncedAt = clock.GetUtcNow(), SyncError = null, SyncAction = null };
                }
            }
            catch (GoogleHealthAccessException e)
            {
                failures.Add(e);
            }
            catch (Exception e) when (e is HttpRequestException or InvalidDataException or JsonException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                var reconnect = e is GoogleTokens.ReconnectException or HttpRequestException { StatusCode: HttpStatusCode.Unauthorized };
                var status = (int?)(e as HttpRequestException)?.StatusCode;
                var reason = e switch
                {
                    _ when reconnect => "RECONNECT_REQUIRED",
                    OperationCanceledException when timeout.IsCancellationRequested => "SYNC_DEADLINE",
                    OperationCanceledException => "TIMEOUT",
                    InvalidDataException or JsonException => "INVALID_RESPONSE",
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } => "RATE_LIMIT_EXCEEDED",
                    HttpRequestException { StatusCode: null } => "NETWORK_ERROR",
                    _ => "HTTP_ERROR"
                };
                issues.Add(new SyncIssue(reason == "SYNC_DEADLINE" ? "sync" : refreshing ? "token refresh" : reader.Operation, status, reason));
                var error = e switch
                {
                    _ when reconnect => "Google access expired. Reconnect Google Health to resume syncing.",
                    OperationCanceledException when refreshing => "Google’s token refresh timed out. Your saved data is unchanged. Try syncing again.",
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                        "Google's request limit was reached. Try syncing later.",
                    _ => "Google Health could not sync. See Sync history for details and try again later."
                };
                account = account with { ReconnectRequired = reconnect, SyncError = error, SyncAction = reconnect ? "reconnect" : null };
            }
            if (superseded) return;
            ct.ThrowIfCancellationRequested();
            if (outcome == "failed" && completed.Count > 0) outcome = "partial";
            if (failures.Count > 0)
            {
                var priorError = issues.Count > 0;
                var denied = Denied(account, failures, issues, outcome == "partial");
                if (!priorError) account = denied;
            }
            var attempt = new SyncAttempt(now, scheduled ? "scheduled" : "manual", outcome,
                (long)clock.GetElapsedTime(started).TotalMilliseconds, issues, windowDays, retries, completed.Count, historicalDates.Count);
            foreach (var issue in issues)
                logger.LogWarning("Health sync {Trigger} {Outcome}: {Operation}, HTTP {Status}, {Reason} ({DurationMs} ms, {Days} days, {Retries} retries)",
                    attempt.Trigger, outcome, issue.Operation, issue.Status, issue.Reason, attempt.DurationMs, windowDays, retries);
            var oldest = Today(account.TimeZone).AddDays(1 - account.HistoryDays);
            store.SaveChanges(owner, account with
            {
                LastAttempt = clock.GetUtcNow(),
                SyncHistory = [attempt, .. (account.SyncHistory ?? []).Take(HistoryLimit - 1)],
                WorkoutLinks = account.WorkoutLinks is { Count: > 0 } && completed.Contains("exercise")
                    ? LinksFor(account, store.ReadDays(owner, oldest, today)) : account.WorkoutLinks,
                AndroidDays = account.AndroidDays?.Where(row => row.Date >= oldest).ToArray()
            }, [], oldest);

            async Task RenewAsync()
            {
                refreshing = true;
                account = await RefreshAsync(owner, account, timeout.Token, Retrying);
                refreshing = false;
            }

            async Task ImportAsync()
            {
                var renewed = account.Grant.ExpiresAt <= now.AddMinutes(2);
                if (renewed) await RenewAsync();
                // Calendar rows in older databases were also placeholders for failed reads.
                // Verify once, then revisit only the overlap and uncovered stream/date pairs.
                windowDays = account.Coverage == null ? 7 : 3;
                var range = new SyncRange(today.AddDays(1 - windowDays.Value), today);
                HashSet<string>? eligible = null, selected = null;
                while (true)
                {
                    var cached = store.ReadDays(owner, range.From.AddDays(-1), range.Through);
                    HealthRead read;
                    try { read = await FetchAsync(range, selected, cached); }
                    catch (HttpRequestException e) when (!superseded && !renewed && e.StatusCode == HttpStatusCode.Unauthorized)
                    {
                        var previous = account.Grant;
                        await RenewAsync();
                        renewed = true;
                        if (!previous.Scopes.SequenceEqual(account.Grant.Scopes))
                        {
                            eligible = selected = null;
                            range = new(today.AddDays(1 - windowDays.Value), today);
                        }
                        continue;
                    }
                    if (superseded) return;
                    ct.ThrowIfCancellationRequested();
                    failures.AddRange(read.Denied);
                    if (read.Completed > 0)
                    {
                        completed.UnionWith(read.Succeeded);
                        if (selected != null) historicalDates.UnionWith(read.Days.Select(day => day.Date));
                        var coverage = account.Coverage?.ToDictionary() ?? [];
                        foreach (var type in read.Requested)
                        {
                            var previous = coverage.GetValueOrDefault(type) ?? [];
                            coverage[type] = read.Succeeded.Contains(type) ? range.Include(previous, history.From) : previous;
                        }
                        account = account with { Coverage = coverage };
                        // Withings can finish (or be disconnected) while Google is reading this window.
                        if (account.Withings != null || cached.Any(day => day.Withings != null))
                        {
                            var measurements = account.Withings == null ? null : store.ReadDays(owner, range.From, range.Through)
                                .ToDictionary(day => day.Date, day => day.Withings);
                            for (var i = 0; i < read.Days.Count; i++)
                                read.Days[i] = read.Days[i] with { Withings = measurements?.GetValueOrDefault(read.Days[i].Date) };
                        }
                        store.SaveChanges(owner, account, read.Days, history.From);
                    }
                    if (read.Denied.Any(e => e.Reason is "RATE_LIMIT_EXCEEDED" or "SYNC_DEADLINE")) return;
                    // Leave enough time for an in-flight read and retry. The next sync picks up saved gaps.
                    var reserve = Math.Min(settings.SyncTimeoutSeconds / 2, 2 * settings.GoogleTimeoutSeconds);
                    if (clock.GetElapsedTime(started) >= TimeSpan.FromSeconds(settings.SyncTimeoutSeconds - reserve)) return;
                    eligible ??= [.. read.Succeeded];
                    eligible.ExceptWith(read.Requested.Except(read.Succeeded));
                    if (failures.Any(e => e.Operation is "exercise" or "daily-resting-heart-rate" or "daily-heart-rate-zones"))
                        eligible.Remove("cardio estimate");
                    if (eligible.Count == 0 || history.NextBatch(account.Coverage!, eligible) is not { } batch) return;
                    (range, selected) = batch;
                }
            }

            async Task<HealthRead> FetchAsync(SyncRange range, HashSet<string>? selected, IReadOnlyList<HealthDay> cached)
            {
                // Keep settings, workout and disconnect operations available during long reads.
                gate.Release();
                try
                {
                    return await reader.ReadAsync(account.Grant.AccessToken, account.Grant.Scopes.ToHashSet(StringComparer.Ordinal),
                        range.From, range.Through, ct, cached, TimeZoneInfo.FindSystemTimeZoneById(account.TimeZone), timeout.Token, selected);
                }
                finally
                {
                    await gate.WaitAsync(CancellationToken.None);
                    var current = store.ReadMetadata(owner);
                    if (current == null || current.Grant.AccessToken != account.Grant.AccessToken ||
                        current.TimeZone != account.TimeZone || !current.Grant.Scopes.SequenceEqual(account.Grant.Scopes))
                        superseded = true;
                    else
                        account = current;
                }
            }
        }
        finally { gate.Release(); }
    }

    private static HealthAccount Denied(HealthAccount account, List<GoogleHealthAccessException> errors,
        List<SyncIssue> issues, bool partial)
    {
        issues.AddRange(errors.Select(e => new SyncIssue(e.Operation, (int?)e.StatusCode, e.Reason)));
        var primary = errors.FirstOrDefault(e => e.Action != null) ?? errors[0];
        if (primary.Reason == "SYNC_DEADLINE")
            return account with { SyncError = (partial ? "Partial sync. " : "Sync stopped. ") + primary.Guidance, SyncAction = null };
        var operations = string.Join(", ", errors.Take(3).Select(e => e.Operation.Replace('-', ' ')));
        if (errors.Count > 3) operations += $" and {errors.Count - 3} more";
        var prefix = partial ? "Partial sync. Could not update" : "Google Health could not update";
        var detail = errors.All(e => e.Reason == primary.Reason) ? primary.Reason : "see Sync history";
        var status = primary.StatusCode is { } code ? $"HTTP {(int)code}, " : "";
        var message = $"{prefix} {operations} ({status}{detail}). {primary.Guidance}";
        return account with { SyncError = message, SyncAction = primary.Action };
    }

    private async Task<HealthAccount> RefreshAsync(string owner, HealthAccount account, CancellationToken ct, Action? retrying = null)
    {
        var grant = await tokens.RefreshAsync(account.Grant, ct, retrying);
        var keepDays = RetainsCachedScopes(account.Grant, grant);
        var updated = keepDays
            ? account with { Grant = grant }
            : new HealthAccount(grant, account.Email, account.TimeZone, [], SyncHistory: account.SyncHistory,
                Layout: account.Layout, AndroidDays: account.AndroidDays,
                WorkoutLinks: grant.Scopes.Contains(GoogleScopes.Activity) ? account.WorkoutLinks : null,
                Endurain: account.Endurain, HistoryDays: account.HistoryDays, Withings: account.Withings?.ResetHistory());
        // A rotated refresh token must survive even if the following data read fails.
        if (keepDays) store.SaveMetadata(owner, updated);
        else store.Save(owner, updated);
        return updated;
    }
}

internal sealed class SyncWorker(HealthAccounts accounts, AccountStore store, DashboardSettings settings,
    IHostApplicationLifetime lifetime, ILogger<SyncWorker> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, Lazy<Task>> running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task>> withings = new(StringComparer.Ordinal);

    internal bool IsRunning(string owner) => running.ContainsKey(owner) || withings.ContainsKey(owner);

    internal Task StartWithingsAsync(string owner, bool scheduled = false) =>
        withings.GetOrAdd(owner, key => new Lazy<Task>(() => RunWithingsAsync(key, scheduled))).Value;

    internal Task StartSyncAsync(string owner, bool scheduled = false) =>
        running.GetOrAdd(owner, key => new Lazy<Task>(() => RunAsync(key, scheduled))).Value;

    internal Task? TryStartHistory(string owner, SyncRequest request)
    {
        var run = new Lazy<Task>(() => RunAsync(owner, false, request));
        return running.TryAdd(owner, run) ? run.Value : null;
    }

    private async Task RunAsync(string owner, bool scheduled, SyncRequest? request = null)
    {
        try
        {
            var google = accounts.SyncAsync(owner, scheduled, lifetime.ApplicationStopping, request);
            var measurements = settings.WithingsConfigured && request?.RecheckWorkouts != true
                ? StartWithingsAsync(owner, scheduled) : Task.CompletedTask;
            await Task.WhenAll(google, measurements);
        }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) { }
        catch (Exception e)
        {
            logger.LogWarning("Sync failed: {ErrorType}", e.GetType().Name);
        }
        finally { running.TryRemove(owner, out _); }
    }

    private async Task RunWithingsAsync(string owner, bool scheduled)
    {
        try { await accounts.SyncWithingsAsync(owner, scheduled, lifetime.ApplicationStopping); }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) { }
        catch (Exception e) { logger.LogWarning("Withings sync failed: {ErrorType}", e.GetType().Name); }
        finally { withings.TryRemove(owner, out _); }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await Task.WhenAll(running.Values.Concat(withings.Values).Select(run => run.Value)).WaitAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!settings.Configured || settings.SyncMinutes == 0)
            return;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            foreach (var owner in store.Owners())
            {
                stoppingToken.ThrowIfCancellationRequested();
                await StartSyncAsync(owner, scheduled: true);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
