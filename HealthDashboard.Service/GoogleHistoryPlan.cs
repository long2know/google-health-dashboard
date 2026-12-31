namespace HealthDashboard;

// A failed date can be skipped for this pass, but only successful reads enter persisted coverage.
internal sealed class GoogleHistoryPlan(SyncRange history, IReadOnlyDictionary<string, SyncRange[]> coverage,
    IEnumerable<string> streams)
{
    private readonly Dictionary<string, SyncRange[]> checkedOrSkipped = coverage.ToDictionary();
    private readonly HashSet<string> eligible = new(streams, StringComparer.Ordinal);
    private readonly Stack<(SyncRange Range, string Type)> retries = [];
    private readonly Dictionary<string, int> splits = [];

    internal (SyncRange Range, HashSet<string> Streams)? Next()
    {
        while (retries.TryPop(out var retry))
            if (eligible.Contains(retry.Type)) return (retry.Range, [retry.Type]);
        return history.NextBatch(checkedOrSkipped, eligible);
    }

    internal void Complete(SyncRange range, HashSet<string> selected, HealthRead read)
    {
        eligible.ExceptWith(selected.Except(read.Requested));
        foreach (var type in read.Succeeded)
            checkedOrSkipped[type] = range.Include(checkedOrSkipped[type], history.From);
    }

    internal bool SplitOrSkip(SyncRange range, GoogleHealthAccessException failure)
    {
        var type = failure.Operation;
        if (!eligible.Contains(type)) return false;
        if (failure.Reason == "INVALID_RESPONSE" && type != "electrocardiogram")
        {
            // Five splits isolate one day in a 28-day batch. Bound retries for a broken endpoint.
            if (range.Days > 1 && splits.GetValueOrDefault(type) < 5)
            {
                splits[type] = splits.GetValueOrDefault(type) + 1;
                var middle = range.From.AddDays(range.Days / 2);
                retries.Push((new(range.From, middle.AddDays(-1)), type));
                retries.Push((new(middle, range.Through), type));
                return true;
            }
            if (range.Days == 1)
                checkedOrSkipped[type] = range.Include(checkedOrSkipped[type], history.From);
            else
                eligible.Remove(type);
        }
        else
            eligible.Remove(type);
        if (type is "exercise" or "daily-resting-heart-rate" or "daily-heart-rate-zones")
            eligible.Remove("cardio estimate");
        return false;
    }
}
