using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace HealthDashboard;

internal sealed partial class HealthAccounts(
    AccountStore store, GoogleTokens tokens, IHttpClientFactory http, DashboardSettings settings, TimeProvider clock,
    ILogger<HealthAccounts> logger)
{
    private const int HistoryLimit = 20;
    internal const int DefaultDays = 90;
    internal const int MaxDays = 7300;
    internal static readonly string Version = typeof(HealthAccounts).Assembly.GetName().Version!.ToString(3);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> locks = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, HistoryBatch> googleBatches = new(StringComparer.Ordinal);

    private SemaphoreSlim Gate(string owner) => locks.GetOrAdd(owner, _ => new SemaphoreSlim(1, 1));

    private DateOnly Today(string zone) => DateOnly.FromDateTime(
        TimeZoneInfo.ConvertTime(clock.GetUtcNow(), TimeZoneInfo.FindSystemTimeZoneById(zone)).DateTime);

    internal sealed record HistoryBatch(DateOnly From, DateOnly Through, string[] Streams);
    internal sealed record HistoryProgress(int Checked, int Total, int WorkoutDays, int CompleteStreams, int Streams,
        HistoryBatch? Current = null);

    internal object SyncStatus(string? owner, SyncState sync)
    {
        var account = owner == null || !sync.Active ? null : store.ReadMetadata(owner);
        var today = Today(account?.TimeZone ?? "UTC");
        return new
        {
            syncRunning = sync.Active,
            googleRunning = sync.Google,
            withingsRunning = sync.Withings,
            endurainRunning = sync.Endurain,
            historyProgress = Progress(account, today, owner),
            withings = account?.Withings == null ? null : WithingsView(account.Withings, account.HistoryDays, today),
            endurain = EndurainView(account, null, today)
        };
    }

    private HistoryProgress? Progress(HealthAccount? account, DateOnly today, string? owner = null)
    {
        if (account?.Coverage is not { Count: > 0 } coverage) return null;
        int Checked(SyncRange[] ranges) => SyncRange.Progress(ranges, today, account.HistoryDays).Checked;
        var counts = coverage.Values.Select(Checked).ToArray();
        return new(counts.Sum(), account.HistoryDays * counts.Length,
            Checked(coverage.GetValueOrDefault("exercise") ?? []), counts.Count(n => n == account.HistoryDays), counts.Length,
            owner == null ? null : googleBatches.GetValueOrDefault(owner));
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
            if (!links.Separate && links.Strava == null && links.Endurain == null) updated.Remove(id);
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
                using var client = http.CreateClient("endurain");
                await new EndurainClient(client).VerifyAsync(connection, ct);
            }
            if (connection != account.Endurain)
                store.ReplaceEndurain(owner, account with
                {
                    Endurain = connection,
                    EndurainSync = connection == null ? null : new EndurainHistory(Guid.NewGuid(), [])
                });
            return true;
        }
        finally { gate.Release(); }
    }

    internal async Task<EndurainActivity?> FindEndurainAsync(string owner, string id, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(id) || id.Length > 45) return null;
        var account = store.ReadWithActivities(owner);
        if (account?.Endurain is not { } connection || !EndurainTransport.Allowed(connection.BaseUrl, settings)) return null;
        using var client = http.CreateClient("endurain");
        var api = new EndurainClient(client);
        var today = Today(account.TimeZone);
        var log = WorkoutLog.Build(account, today.AddDays(1 - account.HistoryDays), today);
        if (log.Details.TryGetValue(id, out var session))
            return await api.ReadActivityAsync(connection, session, ct);
        // Existing links can still be opened before the first import after an upgrade.
        var links = account.WorkoutLinks?.GetValueOrDefault(id);
        if (account.EndurainSync != null || links?.Separate == true || FindWorkout(account, id) is not { } entry) return null;
        return await api.FindAsync(connection, entry.Workout, entry.Date, links, ct);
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

    internal object View(DashboardUser? user, string? notice = null, SyncState sync = default)
    {
        var account = user == null ? null : store.ReadWithActivities(user.Owner);
        var zone = account?.TimeZone ?? "UTC";
        var today = Today(zone);
        var historyDays = account?.HistoryDays ?? DefaultDays;
        var oldest = today.AddDays(1 - historyDays);
        var log = account == null ? null : WorkoutLog.Build(account, oldest, today);
        var days = log?.Days ?? [];
        var calendarDays = account?.CalendarDays ?? historyDays;
        var manualStart = today.AddDays(1 - (account?.ManualDays ?? historyDays));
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
            syncRunning = account != null && sync.Active,
            googleRunning = account != null && sync.Google,
            withingsRunning = account?.Withings != null && sync.Withings,
            endurainRunning = account?.Endurain != null && sync.Endurain,
            syncHistory = account?.SyncHistory ?? [],
            historyDays,
            calendarDays,
            exerciseFrom = exercise?.Through >= oldest ? (exercise.From < oldest ? oldest : exercise.From) : (DateOnly?)null,
            exerciseThrough = exercise?.Through >= oldest ? exercise.Through : (DateOnly?)null,
            historyProgress = Progress(account, today, user?.Owner),
            withings = WithingsView(account?.Withings, historyDays, today),
            layout = account?.Layout,
            endurainUrl = account?.Endurain?.BaseUrl,
            endurain = EndurainView(account, log, today),
            androidDays = account?.AndroidDays?.Where(row => row.Date >= manualStart && row.Date <= today) ?? [],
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
            {
                var sameZone = previous?.TimeZone == zone;
                var next = new HealthAccount(grant, user.Email, zone, [], SyncHistory: previous?.SyncHistory,
                    Layout: previous?.Layout, AndroidDays: previous?.AndroidDays, ManualHistoryDays: previous?.ManualHistoryDays,
                    WorkoutLinks: grant.Scopes.Contains(GoogleScopes.Activity) ? previous?.WorkoutLinks : null,
                    Endurain: previous?.Endurain, HistoryDays: previous?.HistoryDays ?? DefaultDays,
                    Withings: sameZone ? previous?.Withings : previous?.Withings?.ResetHistory(), EndurainSync: previous?.EndurainSync,
                    StepBoard: grant.Scopes.Contains(GoogleScopes.Activity) ? previous?.StepBoard : null);
                if (sameZone) store.ResetGoogle(user.Owner, next);
                else store.Save(user.Owner, next);
            }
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
                var oldest = today.AddDays(1 - account.CalendarDays);
                if (readings.Date < oldest || readings.Date > today) return false;
                var entries = (account.AndroidDays ?? []).Where(row => row.Date != readings.Date &&
                    row.Date >= today.AddDays(1 - account.ManualDays)).ToList();
                var manualDays = account.ManualHistoryDays;
                if (readings.Values.Count > 0)
                {
                    entries.Add(readings);
                    // An entry on an extended source date survives trimming or disconnecting that source.
                    if (readings.Date < today.AddDays(1 - account.ManualDays)) manualDays = account.CalendarDays;
                }
                account = account with { AndroidDays = entries, ManualHistoryDays = entries.Count == 0 ? null : manualDays };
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
        // An explicit resume may span several bounded passes. Keep one quota across all of them.
        using var quota = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = 100, TokensPerPeriod = 3, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = 3, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
        while (await SyncPassAsync(owner, scheduled, ct, request, quota))
            ct.ThrowIfCancellationRequested();
    }

    private async Task<bool> SyncPassAsync(string owner, bool scheduled, CancellationToken ct, SyncRequest? request, RateLimiter quota)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account == null || account.ReconnectRequired || !settings.Allows(account.Email))
                return false;
            var now = clock.GetUtcNow();
            if (scheduled && (settings.SyncMinutes == 0 || account.LastAttempt > now.AddMinutes(-settings.SyncMinutes)))
                return false;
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
            var previousChecks = Progress(account, today)?.Checked ?? 0;
            SyncRange? activeRange = null;
            var issues = new List<SyncIssue>();
            var failures = new List<GoogleHealthAccessException>();
            var outcome = "failed";
            var paused = false;
            var refreshing = false;
            var superseded = false;
            var retries = 0;
            var completed = new HashSet<string>(StringComparer.Ordinal);
            var historicalDates = new HashSet<DateOnly>();
            int? windowDays = null;
            void Retrying() => Interlocked.Increment(ref retries);
            using var client = http.CreateClient("health");
            var reader = new GoogleHealthClient(client, Retrying, quota, isolateFailures: true);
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
                RecordFailure(e);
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
                issues.Add(new SyncIssue(reason == "SYNC_DEADLINE" ? "sync" : refreshing ? "token refresh" : reader.Operation,
                    status, reason, activeRange?.From, activeRange?.Through));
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
            if (superseded) return false;
            ct.ThrowIfCancellationRequested();
            if (outcome == "failed" && completed.Count > 0) outcome = "partial";
            if (failures.Count > 0 && issues.Count == failures.Count)
                account = Denied(account, failures, outcome == "partial");
            var newChecks = Math.Max(0, (Progress(account, today)?.Checked ?? 0) - previousChecks);
            var attempt = new SyncAttempt(now, scheduled ? "scheduled" : "manual", outcome,
                (long)clock.GetElapsedTime(started).TotalMilliseconds, issues, windowDays, retries, completed.Count,
                historicalDates.Count, newChecks);
            foreach (var issue in issues)
                logger.LogWarning("Health sync {Trigger} {Outcome}: {Operation}, HTTP {Status}, {Reason} ({DurationMs} ms, {Days} days, {Retries} retries)",
                    attempt.Trigger, outcome, issue.Operation, issue.Status, issue.Reason, attempt.DurationMs, windowDays, retries);
            var oldest = Today(account.TimeZone).AddDays(1 - account.HistoryDays);
            var manual = account.AndroidDays?.Where(row => row.Date >= today.AddDays(1 - account.ManualDays)).ToArray();
            store.SaveChanges(owner, account with
            {
                LastAttempt = clock.GetUtcNow(),
                SyncHistory = [attempt, .. (account.SyncHistory ?? []).Take(HistoryLimit - 1)],
                WorkoutLinks = account.WorkoutLinks is { Count: > 0 } && completed.Contains("exercise")
                    ? LinksFor(account, store.ReadDays(owner, oldest, today)) : account.WorkoutLinks,
                AndroidDays = manual, ManualHistoryDays = manual is { Length: > 0 } ? account.ManualHistoryDays : null
            }, [], oldest);
            return request?.ResumeHistory == true && paused && newChecks > 0 && issues.All(issue => issue.Reason == "INVALID_RESPONSE");

            void RecordFailure(GoogleHealthAccessException error)
            {
                failures.Add(error);
                issues.Add(new(error.Operation, (int?)error.StatusCode, error.Reason, activeRange?.From, activeRange?.Through));
            }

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
                GoogleHistoryPlan? plan = null;
                HashSet<string>? selected = null;
                if (request?.ResumeHistory == true && account.Coverage is { Count: > 0 } saved)
                {
                    plan = new(history, saved, saved.Keys);
                    if (plan.Next() is not { } pending) return;
                    windowDays = 0;
                    (range, selected) = pending;
                }
                while (true)
                {
                    activeRange = range;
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
                            plan = null;
                            selected = null;
                            windowDays = account.Coverage == null ? 7 : 3;
                            range = new(today.AddDays(1 - windowDays.Value), today);
                        }
                        continue;
                    }
                    if (superseded) return;
                    ct.ThrowIfCancellationRequested();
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
                        store.SaveChanges(owner, account, read.Days, history.From);
                    }
                    if (selected != null) plan!.Complete(range, selected, read);
                    foreach (var error in read.Denied)
                        if (plan == null || !plan.SplitOrSkip(range, error)) RecordFailure(error);
                    if (read.Denied.Any(e => e.Reason is "RATE_LIMIT_EXCEEDED" or "SYNC_DEADLINE")) return;
                    if (plan == null && read.Completed == 0) return;
                    plan ??= new(history, account.Coverage!, read.Succeeded);
                    if (plan.Next() is not { } batch) return;
                    // Leave enough time for an in-flight read and retry.
                    var reserve = Math.Min(settings.SyncTimeoutSeconds / 2, 2 * settings.GoogleTimeoutSeconds);
                    if (clock.GetElapsedTime(started) >= TimeSpan.FromSeconds(settings.SyncTimeoutSeconds - reserve))
                    {
                        paused = true;
                        return;
                    }
                    (range, selected) = batch;
                }
            }

            async Task<HealthRead> FetchAsync(SyncRange range, HashSet<string>? selected, IReadOnlyList<HealthDay> cached)
            {
                // Keep settings, workout and disconnect operations available during long reads.
                googleBatches[owner] = new(range.From, range.Through, selected?.Order().ToArray() ?? []);
                gate.Release();
                try
                {
                    return await reader.ReadAsync(account.Grant.AccessToken, account.Grant.Scopes.ToHashSet(StringComparer.Ordinal),
                        range.From, range.Through, ct, cached, TimeZoneInfo.FindSystemTimeZoneById(account.TimeZone), timeout.Token, selected);
                }
                finally
                {
                    googleBatches.TryRemove(owner, out _);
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

    private static HealthAccount Denied(HealthAccount account, List<GoogleHealthAccessException> errors, bool partial)
    {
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
                Layout: account.Layout, AndroidDays: account.AndroidDays, ManualHistoryDays: account.ManualHistoryDays,
                WorkoutLinks: grant.Scopes.Contains(GoogleScopes.Activity) ? account.WorkoutLinks : null,
                Endurain: account.Endurain, HistoryDays: account.HistoryDays, Withings: account.Withings,
                EndurainSync: account.EndurainSync, StepBoard: grant.Scopes.Contains(GoogleScopes.Activity) ? account.StepBoard : null);
        // A rotated refresh token must survive even if the following data read fails.
        if (keepDays) store.SaveMetadata(owner, updated);
        else store.ResetGoogle(owner, updated);
        return updated;
    }
}

internal readonly record struct SyncState(bool Google, bool Withings, bool Endurain)
{
    internal bool Active => Google || Withings || Endurain;
}

internal sealed class SyncWorker(HealthAccounts accounts, AccountStore store, DashboardSettings settings,
    IHostApplicationLifetime lifetime, ILogger<SyncWorker> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<string, Lazy<Task>> running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task>> withings = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, Lazy<Task>> endurain = new(StringComparer.Ordinal);

    internal SyncState State(string? owner) => owner == null ? default :
        new(running.ContainsKey(owner), withings.ContainsKey(owner), endurain.ContainsKey(owner));

    internal bool IsRunning(string owner) => State(owner).Active;

    internal Task? TryStartEndurain(string owner, int? historyDays)
    {
        var run = new Lazy<Task>(() => RunEndurainAsync(owner, false, false, historyDays));
        return endurain.TryAdd(owner, run) ? run.Value : null;
    }

    internal Task? TryStartWithings(string owner, int? historyDays)
    {
        var run = new Lazy<Task>(() => RunWithingsAsync(owner, false, historyDays));
        return withings.TryAdd(owner, run) ? run.Value : null;
    }

    internal Task StartWithingsAsync(string owner, bool scheduled = false) =>
        withings.GetOrAdd(owner, key => new Lazy<Task>(() => RunWithingsAsync(key, scheduled))).Value;

    internal Task StartEndurainAsync(string owner, bool scheduled = false, bool recheck = false) =>
        endurain.GetOrAdd(owner, key => new Lazy<Task>(() => RunEndurainAsync(key, scheduled, recheck))).Value;

    internal Task StartSyncAsync(string owner, bool scheduled = false) =>
        Task.WhenAll(running.GetOrAdd(owner, key => new Lazy<Task>(() => RunGoogleAsync(key, scheduled))).Value,
            settings.WithingsConfigured ? StartWithingsAsync(owner, scheduled) : Task.CompletedTask,
            StartEndurainAsync(owner, scheduled));

    internal Task? TryStartHistory(string owner, SyncRequest request)
    {
        var run = new Lazy<Task>(() => RunGoogleAsync(owner, false, request));
        if (!running.TryAdd(owner, run)) return null;
        var google = run.Value;
        if (request.ResumeHistory) return google;
        var account = store.ReadMetadata(owner);
        var measurements = settings.WithingsConfigured && !request.RecheckWorkouts && account?.Withings is { HistoryDays: null }
            ? StartWithingsAsync(owner) : Task.CompletedTask;
        var activities = account?.Endurain != null && (request.RecheckWorkouts || account.EndurainSync?.HistoryDays == null)
            ? StartEndurainAsync(owner, recheck: request.RecheckWorkouts) : Task.CompletedTask;
        return Task.WhenAll(google, measurements, activities);
    }

    private async Task RunGoogleAsync(string owner, bool scheduled, SyncRequest? request = null)
    {
        try { await accounts.SyncAsync(owner, scheduled, lifetime.ApplicationStopping, request); }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) { }
        catch (Exception e)
        {
            logger.LogWarning("Sync failed: {ErrorType}", e.GetType().Name);
        }
        finally { running.TryRemove(owner, out _); }
    }

    private async Task RunWithingsAsync(string owner, bool scheduled, int? historyDays = null)
    {
        try { await accounts.SyncWithingsAsync(owner, scheduled, lifetime.ApplicationStopping, historyDays); }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) { }
        catch (Exception e) { logger.LogWarning("Withings sync failed: {ErrorType}", e.GetType().Name); }
        finally { withings.TryRemove(owner, out _); }
    }

    private async Task RunEndurainAsync(string owner, bool scheduled, bool recheck, int? historyDays = null)
    {
        try { await accounts.SyncEndurainAsync(owner, scheduled, recheck, lifetime.ApplicationStopping, historyDays); }
        catch (OperationCanceledException) when (lifetime.ApplicationStopping.IsCancellationRequested) { }
        catch (Exception e) { logger.LogWarning("Endurain sync failed: {ErrorType}", e.GetType().Name); }
        finally { endurain.TryRemove(owner, out _); }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await Task.WhenAll(running.Values.Concat(withings.Values).Concat(endurain.Values)
            .Select(run => run.Value)).WaitAsync(cancellationToken);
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
