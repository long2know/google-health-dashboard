using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.Data.Sqlite;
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

    private SyncRange RecentRange(HealthAccount account, SyncRange history)
    {
        // Day zero is today: a seven-day delay includes the same weekday last week.
        var daysBack = Math.Min(history.Days - 1, account.SyncLookbackDays ?? settings.SyncLookbackDays);
        return new(history.Through.AddDays(-daysBack), history.Through);
    }

    internal async Task<bool> SaveSyncLookbackAsync(string owner, int? days, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account == null) return false;
            store.SaveMetadata(owner, account with { SyncLookbackDays = days });
            return true;
        }
        finally { gate.Release(); }
    }

    internal bool ValidImport(string owner, SourceSyncRequest? request)
    {
        if (request is { ResumeHistory: true, ChangesRange: true } or { ResumeHistory: true, RestartHistory: true })
            return false;
        if (request?.HistoryFrom is not { } start)
            return request?.HistoryDays is null or (>= DefaultDays and <= MaxDays) ||
                request is { HistoryDays: 0 } and not SyncRequest;
        return request.HistoryDays == null && start >= new DateOnly(1970, 1, 1) &&
            start <= Today(store.ReadMetadata(owner)?.TimeZone ?? "UTC");
    }

    internal sealed record HistoryBatch(DateOnly From, DateOnly Through, string[] Streams);
    internal sealed record MetricProgress(string Type, int CheckedDays);
    internal sealed record HistoryProgress(int Checked, int Total, int WorkoutDays, int CompleteStreams, int Streams,
        MetricProgress[] Metrics, HistoryBatch? Current = null);

    internal object SyncStatus(string? owner, SyncState sync, bool brief = false)
    {
        var account = owner == null ? null : store.ReadMetadata(owner);
        var today = Today(account?.TimeZone ?? "UTC");
        if (brief)
            return new
            {
                signedIn = account != null, today, syncRunning = sync.Active,
                latestRunId = account?.SyncRuns?.FirstOrDefault()?.Id,
                syncLookbackDays = account?.SyncLookbackDays,
                providerRevision = account?.Providers?.Revision
            };
        return new
        {
            signedIn = account != null,
            today,
            providerRevision = account?.Providers?.Revision,
            syncRunning = sync.Active,
            googleRunning = sync.Google,
            withingsRunning = sync.Withings,
            endurainRunning = sync.Endurain,
            syncRuns = Runs(account, sync),
            historyProgress = Progress(account, today, owner),
            withings = account?.Withings == null ? null : WithingsView(account, today),
            endurain = EndurainView(account, null, today)
        };
    }

    private HistoryProgress? Progress(HealthAccount? account, DateOnly today, string? owner = null)
    {
        if (account?.Coverage is not { Count: > 0 } coverage) return null;
        var days = account.GoogleHistory(today).Days;
        int Checked(SyncRange[] ranges) => SyncRange.Progress(ranges, today, days).Checked;
        var counts = coverage.Select(item => new MetricProgress(item.Key, Checked(item.Value)))
            .OrderBy(metric => metric.Type, StringComparer.Ordinal).ToArray();
        return new(counts.Sum(metric => metric.CheckedDays), days * counts.Length,
            Checked(coverage.GetValueOrDefault("exercise") ?? []), counts.Count(metric => metric.CheckedDays == days), counts.Length, counts,
            owner == null ? null : googleBatches.GetValueOrDefault(owner));
    }

    // Location only authorizes live TCX downloads. No cached readings depend on it.
    private static bool RetainsCachedScopes(GoogleGrant previous, GoogleGrant next) =>
        previous.Scopes.All(scope => scope == GoogleScopes.Location || next.Scopes.Contains(scope));

    private (DateOnly Date, WorkoutSummary Workout)? FindWorkout(HealthAccount account, string id)
    {
        if (!WorkoutSummary.IsId(id) || !account.Grant.Scopes.Contains(GoogleScopes.Activity)) return null;
        var today = Today(account.TimeZone);
        foreach (var day in account.Days)
            if (day.Date <= today && day.Workouts?.FirstOrDefault(w => w.Id == id) is { } workout)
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
            if (account == null || connection != null && account.Providers is { Workouts: not "endurain" }) return false;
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
        if (account?.Endurain is not { } connection || !account.UsesEndurain ||
            !EndurainTransport.Allowed(connection.BaseUrl, settings)) return null;
        using var client = http.CreateClient("endurain");
        var api = new EndurainClient(client);
        var today = Today(account.TimeZone);
        var log = WorkoutLog.Build(account, today);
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
        var historyDays = account?.GoogleHistory(today).Days ?? DefaultDays;
        var log = account == null ? null : WorkoutLog.Build(account, today);
        var days = log?.Days ?? [];
        var calendarDays = account?.CalendarDays(today) ?? historyDays;
        var exercise = account?.Coverage?.GetValueOrDefault("exercise")?.LastOrDefault();
        return new
        {
            signedIn = user != null,
            userName = user?.Email ?? "",
            version = Version,
            configured = settings.Configured,
            redirectUri = settings.RedirectUri,
            primaryProvider = account?.Providers?.Primary ?? ProviderSelection.Google,
            primaryProviders = ProviderSelection.PrimaryOptions,
            workoutProvider = account?.WorkoutProvider ?? "none",
            providerRevision = account?.Providers?.Revision,
            hasSavedEndurain = account?.Endurain != null,
            strava = StravaView(account, log),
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
            endurainRunning = account?.UsesEndurain == true && sync.Endurain,
            syncHistory = account?.SyncHistory ?? [],
            syncRuns = Runs(account, sync),
            syncLookbackDays = account?.SyncLookbackDays,
            defaultSyncLookbackDays = settings.SyncLookbackDays,
            historyDays,
            calendarDays,
            exerciseFrom = exercise?.From,
            exerciseThrough = exercise?.Through,
            historyProgress = Progress(account, today, user?.Owner),
            withings = WithingsView(account, today),
            layout = account?.Layout,
            endurainUrl = account?.UsesEndurain == true ? account.Endurain?.BaseUrl : null,
            endurain = EndurainView(account, log, today),
            androidDays = account?.AndroidDays?.Where(row => row.Date <= today) ?? [],
            today,
            timeZone = zone,
            days,
            workoutLinks = LinksFor(account, days)
        };
    }

    internal async Task<string> LinkAsync(DashboardUser user, string zone, OpenIdConnectMessage message,
        bool reconnect, CancellationToken ct)
    {
        var gate = Gate(user.Owner);
        await gate.WaitAsync(ct);
        try
        {
            var previous = store.ReadMetadata(user.Owner);
            // A new browser requests only the standard scopes. Its sign-in is not a change
            // to the server's grant, time zone or an import already using that grant.
            if (!reconnect && previous != null)
            {
                if (previous.Email != user.Email)
                    store.SaveMetadata(user.Owner, previous with { Email = user.Email });
                return "signed-in";
            }
            if (GoogleTokens.ReadScopes(message.Scope).Length == 0)
                return "no-scopes";
            var grant = tokens.FromSignIn(message, previous is { ReconnectRequired: false } ? previous.Grant : null);
            if (grant == null)
                return "expired";
            if (previous != null && RetainsCachedScopes(previous.Grant, grant))
                store.SaveMetadata(user.Owner, previous with
                {
                    Grant = grant, Email = user.Email, ReconnectRequired = false, SyncError = null, SyncAction = null
                });
            else
            {
                var next = new HealthAccount(grant, user.Email, previous?.TimeZone ?? zone, [], SyncHistory: previous?.SyncHistory,
                    Layout: previous?.Layout, AndroidDays: previous?.AndroidDays, ManualHistoryDays: previous?.ManualHistoryDays,
                    WorkoutLinks: grant.Scopes.Contains(GoogleScopes.Activity) ? previous?.WorkoutLinks : null,
                    Endurain: previous?.Endurain, HistoryDays: previous?.HistoryDays ?? DefaultDays, HistoryFrom: previous?.HistoryFrom,
                    Withings: previous?.Withings, EndurainSync: previous?.EndurainSync,
                    StepBoard: grant.Scopes.Contains(GoogleScopes.Activity) ? previous?.StepBoard : null, SyncRuns: previous?.SyncRuns,
                    SyncLookbackDays: previous?.SyncLookbackDays, Providers: previous?.Providers, Strava: previous?.Strava);
                if (previous != null) store.ResetGoogle(user.Owner, next);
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
                if (readings.Date > today) return false;
                var calendarDays = account.CalendarDays(today);
                if (readings.Date < today.AddDays(1 - calendarDays))
                {
                    calendarDays = store.ReadWithActivities(owner)!.CalendarDays(today);
                    if (readings.Date < today.AddDays(1 - calendarDays)) return false;
                }
                var entries = (account.AndroidDays ?? []).Where(row => row.Date != readings.Date).ToList();
                var manualDays = account.ManualHistoryDays;
                if (readings.Values.Count > 0)
                {
                    entries.Add(readings);
                    if (readings.Date < account.GoogleHistory(today).From) manualDays = calendarDays;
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

    internal async Task SyncAsync(string owner, bool scheduled, CancellationToken ct, SyncRequest? request = null, Guid? runId = null)
    {
        // Keep one quota across passes. Never reapply a range change or clear workout coverage twice.
        using var quota = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = 100, TokensPerPeriod = 3, ReplenishmentPeriod = TimeSpan.FromSeconds(1),
            QueueLimit = 3, QueueProcessingOrder = QueueProcessingOrder.OldestFirst
        });
        while (await SyncPassAsync(owner, scheduled, ct, request, quota, runId))
        {
            ct.ThrowIfCancellationRequested();
            request = new(ResumeHistory: true);
        }
    }

    private async Task<bool> SyncPassAsync(string owner, bool scheduled, CancellationToken ct, SyncRequest? request,
        RateLimiter quota, Guid? runId)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account == null || account.ReconnectRequired || !settings.Allows(account.Email))
                return false;
            var now = clock.GetUtcNow();
            if (scheduled && (settings.SyncMinutes == 0 || Stopped(account, "google") ||
                account.LastAttempt > now.AddMinutes(-settings.SyncMinutes)))
                return false;
            var started = clock.GetTimestamp();
            var today = Today(account.TimeZone);
            var history = account.GoogleHistory(today);
            if (account.HistoryFrom == null || request is { ChangesHistory: true })
            {
                var coverage = account.Coverage?.ToDictionary();
                if (request?.Range(today) is { } requested && (request.HistoryFrom != null || requested.From < history.From))
                    history = requested;
                if (coverage != null && request is { RestartHistory: true } or { RecheckWorkouts: true })
                    foreach (var type in coverage.Keys)
                        if (request.RestartHistory || type == "exercise") coverage[type] = history.Exclude(coverage[type]);
                account = account with
                {
                    HistoryDays = history.Days, HistoryFrom = history.From,
                    Coverage = coverage
                };
            }
            account = BeginRun(account, runId, "google", scheduled, request, history, request?.RecheckWorkouts == true);
            store.SaveMetadata(owner, account);
            var previousChecks = Progress(account, today)?.Checked ?? 0;
            SyncRange? activeRange = null;
            var phase = "planning import";
            var issues = new List<SyncIssue>();
            var failures = new List<GoogleHealthAccessException>();
            var outcome = "failed";
            var paused = false;
            var refreshing = false;
            var superseded = false;
            var rejectedDays = 0;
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
                if (issues.Count == 0)
                {
                    outcome = "success";
                    account = account with { LastSyncedAt = clock.GetUtcNow(), SyncError = null, SyncAction = null };
                }
            }
            catch (GoogleHealthAccessException e)
            {
                RecordFailure(e);
            }
            catch (Exception e) when (!superseded && e is not OutOfMemoryException)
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
                    HttpRequestException { StatusCode: null } or IOException => "NETWORK_ERROR",
                    SqliteException { SqliteErrorCode: 5 or 6 } => "DATABASE_BUSY",
                    SqliteException { SqliteErrorCode: 13 } => "DATABASE_FULL",
                    SqliteException => "DATABASE_ERROR",
                    HttpRequestException => "HTTP_ERROR",
                    _ => "IMPORT_ERROR"
                };
                var operation = reason == "SYNC_DEADLINE" ? "sync" : refreshing ? "token refresh" :
                    e is HttpRequestException ? reader.Operation : phase;
                issues.Add(new SyncIssue(operation, status, reason, activeRange?.From, activeRange?.Through));
                if (reason is "IMPORT_ERROR" or "DATABASE_ERROR")
                    logger.LogWarning("Google import {Operation} failed: {ErrorType}, SQLite {Code}",
                        operation, e.GetType().Name, (e as SqliteException)?.SqliteExtendedErrorCode);
                var error = e switch
                {
                    _ when reconnect => "Google access expired. Reconnect Google Health to resume syncing.",
                    OperationCanceledException when refreshing => "Google’s token refresh timed out. Your saved data is unchanged. Try syncing again.",
                    HttpRequestException { StatusCode: HttpStatusCode.TooManyRequests } =>
                        "Google's request limit was reached. Try syncing later.",
                    SqliteException { SqliteErrorCode: 5 or 6 } => "The local database is busy. Resume after other writes finish.",
                    SqliteException { SqliteErrorCode: 13 } => "The local database is full. Free space on the data volume before resuming.",
                    SqliteException sqlite => $"Local database error {sqlite.SqliteExtendedErrorCode}. Check the data volume before resuming.",
                    _ when reason == "IMPORT_ERROR" => $"Google import failed while {phase} ({e.GetType().Name}). Completed batches were kept.",
                    _ => "Google Health could not sync. See Sync history for details and try again later."
                };
                account = account with { ReconnectRequired = reconnect, SyncError = error, SyncAction = reconnect ? "reconnect" : null };
            }
            if (superseded) return false;
            ct.ThrowIfCancellationRequested();
            if (outcome == "failed" && completed.Count > 0) outcome = "partial";
            if (failures.Count > 0 && issues.Count == failures.Count + rejectedDays)
                account = Denied(account, failures, outcome == "partial");
            else if (rejectedDays > 0 && rejectedDays == issues.Count)
                account = account with { SyncError = "Some dates could not be saved. Their previous readings were kept and the missing checks are still pending.", SyncAction = null };
            var newChecks = Math.Max(0, (Progress(account, today)?.Checked ?? 0) - previousChecks);
            var attempt = new SyncAttempt(now, scheduled ? "scheduled" : "manual", outcome,
                (long)clock.GetElapsedTime(started).TotalMilliseconds, issues, windowDays, retries, completed.Count,
                historicalDates.Count, newChecks, runId);
            foreach (var issue in issues)
                logger.LogWarning("Health sync {Trigger} {Outcome}: {Operation}, HTTP {Status}, {Reason} ({DurationMs} ms, {Days} days, {Retries} retries)",
                    attempt.Trigger, outcome, issue.Operation, issue.Status, issue.Reason, attempt.DurationMs, windowDays, retries);
            store.SaveMetadata(owner, account with
            {
                LastAttempt = clock.GetUtcNow(),
                SyncHistory = [attempt, .. (account.SyncHistory ?? []).Take(HistoryLimit - 1)],
                WorkoutLinks = account.WorkoutLinks is { Count: > 0 } && completed.Contains("exercise")
                    ? LinksFor(account, store.ReadDays(owner, DateOnly.MinValue, today)) : account.WorkoutLinks
            });
            return !scheduled && paused && (newChecks > 0 || windowDays > 0) &&
                issues.All(issue => issue.Reason is "INVALID_RESPONSE" or "CHECKPOINT_REJECTED");

            void RecordFailure(GoogleHealthAccessException error)
            {
                if (error.ErrorType != null)
                    logger.LogWarning("Google Health {Operation} read failed: {ErrorType}", error.Operation, error.ErrorType);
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
                var range = RecentRange(account, history);
                windowDays = range.Days;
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
                    phase = "loading saved dates";
                    var cached = store.ReadDays(owner, range.From.AddDays(-1), range.Through);
                    phase = selected == null ? "reading recent metrics" : $"reading {string.Join(", ", selected.Order())}";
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
                            range = RecentRange(account, history);
                            windowDays = range.Days;
                        }
                        continue;
                    }
                    if (superseded) return;
                    ct.ThrowIfCancellationRequested();
                    phase = "saving the batch";
                    if (read.Completed > 0) Checkpoint(range, read, read.Days, selected != null);
                    phase = "planning the next batch";
                    if (plan == null && read.Completed != 0)
                        plan = new(history, account.Coverage ?? new Dictionary<string, SyncRange[]>(), read.Succeeded);
                    // The plan skips rejected dates for this pass only. Persisted coverage only
                    // includes the dates whose transaction committed.
                    plan?.Complete(range, selected ?? read.Requested, read);
                    foreach (var error in read.Denied)
                        if (plan == null || !plan.SplitOrSkip(range, error)) RecordFailure(error);
                    if (read.Denied.Any(e => e.Reason is "RATE_LIMIT_EXCEEDED" or "SYNC_DEADLINE")) return;
                    if (plan?.Next() is not { } batch) return;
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

            void Checkpoint(SyncRange range, HealthRead read, IReadOnlyList<HealthDay> days, bool historical)
            {
                ct.ThrowIfCancellationRequested();
                var coverage = account.Coverage?.ToDictionary() ?? [];
                foreach (var type in read.Requested)
                {
                    var previous = coverage.GetValueOrDefault(type) ?? [];
                    coverage[type] = read.Succeeded.Contains(type) ? range.Include(previous) : previous;
                }
                var updated = account with { Coverage = coverage };
                try { store.SaveChanges(owner, updated, days); }
                catch (Exception e) when (rejectedDays < 5 && e is ArgumentException or JsonException or
                    SqliteException { SqliteErrorCode: 18 or 19 })
                {
                    // Size/constraint or serialization errors can be row-specific. Split only
                    // the already fetched data, never retry a locked, full or damaged database.
                    if (days.Count > 1)
                    {
                        var middle = days.Count / 2;
                        Checkpoint(new(range.From, days[middle - 1].Date), read, days.Take(middle).ToArray(), historical);
                        Checkpoint(new(days[middle].Date, range.Through), read, days.Skip(middle).ToArray(), historical);
                        return;
                    }
                    rejectedDays++;
                    var operation = string.Join(", ", read.Succeeded.Order());
                    issues.Add(new(operation, null, "CHECKPOINT_REJECTED", range.From, range.Through));
                    logger.LogWarning("Google checkpoint rejected: {ErrorType}, SQLite {Code}",
                        e.GetType().Name, (e as SqliteException)?.SqliteExtendedErrorCode);
                    return;
                }
                account = updated;
                completed.UnionWith(read.Succeeded);
                if (historical) historicalDates.UnionWith(days.Select(day => day.Date));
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
                    superseded = true;
                    var current = store.ReadMetadata(owner);
                    if (current != null && current.Grant.AccessToken == account.Grant.AccessToken &&
                        current.TimeZone == account.TimeZone && current.Grant.Scopes.SequenceEqual(account.Grant.Scopes))
                    {
                        account = current;
                        superseded = false;
                    }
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
        var metrics = errors.Select(e => e.Operation).Distinct().ToArray();
        var operations = string.Join(", ", metrics.Take(3).Select(type =>
            type == GoogleHealthClient.SleepTemperatureType ? "skin temperature change" : type.Replace('-', ' ')));
        if (metrics.Length > 3) operations += $" and {metrics.Length - 3} more";
        var prefix = partial ? "Partial sync. Could not update" : "Google Health could not update";
        var detail = errors.All(e => e.Reason == primary.Reason) ? primary.Reason : "see Sync history";
        var status = primary.StatusCode is { } code && (int)code >= 400 ? $"HTTP {(int)code}, " : "";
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
                Endurain: account.Endurain, HistoryDays: account.HistoryDays, HistoryFrom: account.HistoryFrom, Withings: account.Withings,
                EndurainSync: account.EndurainSync, StepBoard: grant.Scopes.Contains(GoogleScopes.Activity) ? account.StepBoard : null,
                SyncRuns: account.SyncRuns, SyncLookbackDays: account.SyncLookbackDays,
                Providers: account.Providers, Strava: account.Strava);
        // A rotated refresh token must survive even if the following data read fails.
        if (keepDays) store.SaveMetadata(owner, updated);
        else store.ResetGoogle(owner, updated);
        return updated;
    }
}

internal readonly record struct SyncState(Guid? GoogleId, Guid? WithingsId, Guid? EndurainId, Guid[]? Stopping)
{
    internal bool Google => GoogleId.HasValue;
    internal bool Withings => WithingsId.HasValue;
    internal bool Endurain => EndurainId.HasValue;
    internal bool Active => Google || Withings || Endurain;
    internal bool Contains(Guid id) => GoogleId == id || WithingsId == id || EndurainId == id;
}

internal sealed class SyncWorker(HealthAccounts accounts, AccountStore store, DashboardSettings settings,
    IHostApplicationLifetime lifetime, ILogger<SyncWorker> logger) : BackgroundService
{
    private sealed class Job
    {
        internal readonly Guid Id = Guid.NewGuid();
        internal readonly CancellationTokenSource Stop = new();
        internal readonly Lazy<Task> Work;

        internal Job(Func<Job, Task> run) => Work = new(() => run(this));
    }

    private readonly ConcurrentDictionary<(string Owner, string Source), Job> jobs = new();

    internal SyncState State(string? owner)
    {
        if (owner == null) return default;
        var google = jobs.GetValueOrDefault((owner, "google"));
        var withings = jobs.GetValueOrDefault((owner, "withings"));
        var endurain = jobs.GetValueOrDefault((owner, "endurain"));
        return new(google?.Id, withings?.Id, endurain?.Id, [.. new[] { google, withings, endurain }
            .OfType<Job>().Where(job => job.Stop.IsCancellationRequested).Select(job => job.Id)]);
    }

    internal bool IsRunning(string owner) => State(owner).Active;

    internal bool Stop(string owner, StopSyncRequest request)
    {
        if (!jobs.TryGetValue((owner, request.Source), out var job) || job.Id != request.Id) return false;
        try { job.Stop.Cancel(); }
        catch (ObjectDisposedException) { return false; }
        return true;
    }

    private Task? Start(string owner, string source, bool scheduled, SourceSyncRequest? request = null,
        bool recheck = false, bool join = true)
    {
        var key = (owner, source);
        var candidate = new Job(RunAsync);
        var job = jobs.GetOrAdd(key, candidate);
        if (job != candidate)
        {
            candidate.Stop.Dispose();
            if (!join) return null;
        }
        return job.Work.Value;

        async Task RunAsync(Job current)
        {
            using var cancel = CancellationTokenSource.CreateLinkedTokenSource(lifetime.ApplicationStopping, current.Stop.Token);
            string? outcome = null;
            string? failure = null;
            try
            {
                switch (source)
                {
                    case "google":
                        await accounts.SyncAsync(owner, scheduled, cancel.Token, (SyncRequest?)request, current.Id);
                        break;
                    case "withings":
                        await accounts.SyncWithingsAsync(owner, scheduled, cancel.Token, request, current.Id);
                        break;
                    case "endurain":
                        await accounts.SyncEndurainAsync(owner, scheduled, recheck, cancel.Token, request, current.Id);
                        break;
                }
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested)
            {
                outcome = current.Stop.IsCancellationRequested ? "stopped" : "interrupted";
            }
            catch (Exception e)
            {
                outcome = "failed";
                failure = e is SqliteException sqlite ? $"SQLite {sqlite.SqliteExtendedErrorCode}" : e.GetType().Name;
                logger.LogWarning("{Source} sync failed: {ErrorType}", source, failure);
            }
            finally
            {
                try { await accounts.FinishRunAsync(owner, current.Id, outcome, failure); }
                catch (Exception e) { logger.LogWarning("Could not save {Source} sync result: {ErrorType}", source, e.GetType().Name); }
                jobs.TryRemove(key, out _);
                current.Stop.Dispose();
            }
        }
    }

    internal Task? TryStartEndurain(string owner, SourceSyncRequest? request) =>
        Start(owner, "endurain", false, request, join: false);

    internal Task? TryStartWithings(string owner, SourceSyncRequest? request) =>
        Start(owner, "withings", false, request, join: false);

    internal Task StartWithingsAsync(string owner, bool scheduled = false) =>
        Start(owner, "withings", scheduled)!;

    internal Task StartEndurainAsync(string owner, bool scheduled = false, bool recheck = false) =>
        Start(owner, "endurain", scheduled, recheck: recheck)!;

    internal Task StartSyncAsync(string owner, bool scheduled = false) =>
        Task.WhenAll(Start(owner, "google", scheduled)!,
            settings.WithingsConfigured ? StartWithingsAsync(owner, scheduled) : Task.CompletedTask,
            StartEndurainAsync(owner, scheduled));

    internal Task? TryStartHistory(string owner, SyncRequest request)
    {
        var google = Start(owner, "google", false, request, join: false);
        if (google == null || request.ResumeHistory || request.RestartHistory) return google;
        var account = store.ReadMetadata(owner);
        var measurements = settings.WithingsConfigured && !request.RecheckWorkouts && account?.Withings is { HistoryDays: null }
            ? StartWithingsAsync(owner) : Task.CompletedTask;
        var activities = account?.UsesEndurain == true && (request.RecheckWorkouts || account.EndurainSync?.HistoryDays == null)
            ? StartEndurainAsync(owner, recheck: request.RecheckWorkouts) : Task.CompletedTask;
        return Task.WhenAll(google, measurements, activities);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        await base.StopAsync(cancellationToken);
        await Task.WhenAll(jobs.Values.Select(job => job.Work.Value)).WaitAsync(cancellationToken);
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
