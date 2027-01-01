using System.Net;
using System.Text.Json;

namespace HealthDashboard;

internal sealed partial class HealthAccounts
{
    private static object? EndurainView(HealthAccount? account, WorkoutLog? log, DateOnly today)
    {
        if (account?.Endurain == null) return null;
        var sync = account.EndurainSync;
        var historyDays = account.EndurainHistoryRange(today).Days;
        var range = SyncRange.Progress(sync?.Coverage, today, historyDays);
        return new
        {
            lastSyncedAt = sync?.LastSyncedAt,
            error = sync?.Error,
            from = range.From,
            through = range.Through,
            checkedDays = range.Checked,
            pending = sync?.HasMore ?? false,
            historyDays,
            followsGoogle = sync?.HistoryDays == null,
            imported = log?.Details.Count,
            matched = log?.Matched
        };
    }

    internal bool CanSyncEndurain(string owner) => store.ReadMetadata(owner)?.Endurain != null;

    internal async Task SyncEndurainAsync(string owner, bool scheduled, bool recheck, CancellationToken ct,
        SourceSyncRequest? request = null, Guid? runId = null)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account?.Endurain is not { } connection || !settings.Allows(account.Email)) return;
            var now = clock.GetUtcNow();
            var source = account.EndurainSync ?? new EndurainHistory(Guid.NewGuid(), []);
            if (scheduled && (settings.SyncMinutes == 0 || Stopped(account, "endurain") ||
                source.LastAttempt > now.AddMinutes(-settings.SyncMinutes))) return;
            // Older cursors won't return unchanged activities whose saved summaries omitted the peak.
            if (recheck || request?.RestartHistory == true || !source.IncludesMaxBpm) source = source.Restart();
            var today = Today(account.TimeZone);
            if (request?.ChangesRange == true || source is { HistoryDays: not null, HistoryFrom: null })
            {
                var selected = request?.ChangesRange == true ? request.Range(today) : account.EndurainHistoryRange(today);
                source = source with { HistoryDays = selected?.Days, HistoryFrom = selected?.From };
            }
            account = account with { EndurainSync = source };
            var history = account.EndurainHistoryRange(today);
            account = BeginRun(account, runId, "endurain", scheduled, request, history, recheck);
            store.SaveMetadata(owner, account);
            var start = clock.GetTimestamp();
            var zone = TimeZoneInfo.FindSystemTimeZoneById(account.TimeZone);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(settings.SyncTimeoutSeconds));
            using var client = http.CreateClient("endurain");
            var api = new EndurainClient(client);
            try
            {
                if (!EndurainTransport.Allowed(connection.BaseUrl, settings))
                    throw new InvalidDataException("Endurain address is not allowed.");
                var pages = 0;
                var cursors = new HashSet<string>(StringComparer.Ordinal);
                if (source.Cursor != null) cursors.Add(source.Cursor);
                while (!source.UseList)
                {
                    var initial = source.Cursor == null;
                    EndurainChanges page;
                    try
                    {
                        page = await FetchAsync(token => api.ReadChangesAsync(connection, source.Cursor, zone, token));
                    }
                    catch (HttpRequestException e) when (Current() && !initial && pages == 0 &&
                        e.StatusCode is HttpStatusCode.Gone or HttpStatusCode.BadRequest)
                    {
                        source = source.Restart();
                        continue;
                    }
                    catch (HttpRequestException e) when (Current() && pages == 0 &&
                        e.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented)
                    {
                        source = source with { UseList = true, Cursor = null, Coverage = [], RebuildingFrom = null };
                        break;
                    }
                    if (!Current()) return;
                    if (!cursors.Add(page.Cursor)) throw new InvalidDataException();
                    var snapshot = initial ? history.From : source.RebuildingFrom;
                    var first = snapshot ?? source.Coverage.FirstOrDefault()?.From ?? history.From;
                    var next = source with
                    {
                        Cursor = page.Cursor, HasMore = page.HasMore, RebuildingFrom = page.HasMore ? snapshot : null,
                        Coverage = page.HasMore ? source.Coverage : [new(first, today)]
                    };
                    // A failed transaction must not advance the cursor in the error-status write below.
                    store.SaveActivities(owner, account! with { EndurainSync = next },
                        page.Changes, initial, snapshot != null && !page.HasMore);
                    source = next;
                    pages++;
                    if (!page.HasMore || pages >= 80 || NearDeadline()) break;
                }
                // Older servers only offer date windows. A cursor also needs a bounded backfill for an earlier start.
                var recent = Math.Min(history.Days, source.Coverage.Length == 0 ? 28 : 7);
                var range = source.UseList && request?.ResumeHistory != true ? new SyncRange(today.AddDays(1 - recent), today)
                    : source.UseList ? history.LatestGap(source.Coverage, 28)
                    : source.HasMore ? null : history.LatestGap(source.Coverage, 28);
                while (range != null && pages < 80 && !NearDeadline())
                {
                    var sessions = await FetchAsync(token => api.ReadHistoryAsync(connection, range.From, range.Through, zone, token));
                    if (!Current()) return;
                    var coverage = range.Include(source.Coverage);
                    var gap = history.LatestGap(coverage, 28);
                    var next = source with { Coverage = coverage, HasMore = gap != null };
                    store.SaveActivities(owner, account! with { EndurainSync = next },
                        sessions.ToDictionary(s => s.Id, s => (EndurainSession?)s), true, true, range);
                    source = next;
                    range = gap;
                    pages++;
                }
                var remaining = (!source.UseList && source.HasMore) || range != null;
                source = source with
                {
                    HasMore = remaining, LastSyncedAt = remaining ? source.LastSyncedAt : clock.GetUtcNow(), Error = null
                };
            }
            catch (Exception e) when (e is HttpRequestException or IOException or InvalidDataException or JsonException or OperationCanceledException)
            {
                ct.ThrowIfCancellationRequested();
                if (account?.EndurainSync?.ConnectionId != source.ConnectionId || account.TimeZone != zone.Id) return;
                var status = (e as HttpRequestException)?.StatusCode;
                logger.LogWarning("Endurain sync failed: {ErrorType} {Status}", e.GetType().Name, status);
                source = source with
                {
                    HasMore = source.HasMore || history.LatestGap(source.Coverage, 28) != null,
                    Error = status switch
                    {
                        HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized =>
                            "Endurain rejected the key. Check activities:read access in Profile.",
                        HttpStatusCode.TooManyRequests => "Endurain reached its request limit. Try syncing later.",
                        _ when e is OperationCanceledException => "Endurain timed out. Completed batches were saved.",
                        _ => "Could not sync Endurain. Saved activities were kept. Check the connection in Profile."
                    }
                };
            }
            store.SaveMetadata(owner, account with { EndurainSync = source with { LastAttempt = clock.GetUtcNow() } });

            bool NearDeadline() => clock.GetElapsedTime(start) >= TimeSpan.FromSeconds(settings.SyncTimeoutSeconds - 12);
            bool Current() => account?.EndurainSync?.ConnectionId == source.ConnectionId && account.TimeZone == zone.Id;

            async Task<T> FetchAsync<T>(Func<CancellationToken, Task<T>> fetch)
            {
                gate.Release();
                try { return await fetch(timeout.Token); }
                finally
                {
                    await gate.WaitAsync(CancellationToken.None);
                    account = store.ReadMetadata(owner);
                    ct.ThrowIfCancellationRequested();
                }
            }
        }
        finally { gate.Release(); }
    }
}
