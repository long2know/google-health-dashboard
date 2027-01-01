namespace HealthDashboard;

internal sealed record SyncRun(Guid Id, string Source, string Action, DateOnly From, DateOnly Through,
    DateTimeOffset StartedAt, string Outcome = "running", DateTimeOffset? FinishedAt = null,
    int? Checked = null, int? Total = null, string? Reason = null);

internal sealed record StopSyncRequest(string Source, Guid Id);

internal sealed partial class HealthAccounts
{
    private static bool Stopped(HealthAccount account, string source) =>
        account.SyncRuns?.FirstOrDefault(run => run.Source == source)?.Outcome == "stopped";

    private HealthAccount BeginRun(HealthAccount account, Guid? id, string source, bool scheduled,
        SourceSyncRequest? request, SyncRange range, bool workouts = false)
    {
        if (id == null || account.SyncRuns?.Any(run => run.Id == id) == true) return account;
        var action = scheduled ? "scheduled" : workouts ? "workouts" : request switch
        {
            { RestartHistory: true } => "restart",
            { ResumeHistory: true } => "resume",
            { ChangesRange: true } => "import",
            _ => "sync"
        };
        var current = new SyncRun(id.Value, source, action, range.From, range.Through, clock.GetUtcNow());
        // Keep the most recent automated check separately so it can't crowd out user imports.
        var previous = (account.SyncRuns ?? []).Where(run => run.Source != source ||
            !(run.Action == "scheduled" && scheduled));
        var count = scheduled ? 0 : 1;
        return account with { SyncRuns = [current, .. previous.Where(run =>
            run.Source != source || run.Action == "scheduled" || ++count <= HistoryLimit)] };
    }

    private static IEnumerable<SyncRun> Runs(HealthAccount? account, SyncState state) =>
        (account?.SyncRuns ?? []).Select(run => run.Outcome != "running" ? run :
            !state.Contains(run.Id) ? run with { Outcome = "interrupted" } :
            state.Stopping?.Contains(run.Id) == true ? run with { Outcome = "stopping" } : run);

    internal async Task FinishRunAsync(string owner, Guid id, string? outcome, string? failure)
    {
        var gate = Gate(owner);
        await gate.WaitAsync();
        try
        {
            var account = store.ReadMetadata(owner);
            if (account?.SyncRuns?.FirstOrDefault(item => item.Id == id) is not { } run) return;
            var range = new SyncRange(run.From, run.Through);
            var total = range.Days;
            int Count(SyncRange[]? coverage) => SyncRange.Progress(coverage, range.Through, range.Days).Checked;
            int done;
            string? error;
            var pending = false;
            switch (run.Source)
            {
                case "withings":
                    done = Count(account.Withings?.Coverage);
                    error = account.Withings?.Error;
                    break;
                case "endurain":
                    done = Count(account.EndurainSync?.Coverage);
                    pending = account.EndurainSync?.HasMore == true;
                    error = account.EndurainSync?.Error;
                    break;
                default:
                    var streams = account.Coverage;
                    if (run.Action == "workouts") done = Count(streams?.GetValueOrDefault("exercise"));
                    else
                    {
                        total *= streams?.Count ?? 0;
                        done = streams?.Values.Sum(Count) ?? 0;
                    }
                    error = account.SyncError;
                    break;
            }
            var result = run with
            {
                FinishedAt = clock.GetUtcNow(), Checked = done, Total = total,
                Outcome = outcome ?? (error != null ? "failed" : !pending && total > 0 && done == total ? "complete" : "paused"),
                Reason = outcome == "failed" ? $"Import stopped ({failure}). Completed batches were kept." :
                    outcome == null ? error : null
            };
            store.SaveMetadata(owner, account with
            {
                SyncRuns = account.SyncRuns.Select(entry => entry.Id == id ? result : entry).ToArray()
            });
        }
        finally { gate.Release(); }
    }
}
