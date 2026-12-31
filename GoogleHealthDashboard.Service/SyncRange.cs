namespace GoogleHealthDashboard;

internal sealed record SyncRequest(int? HistoryDays = null, bool RecheckWorkouts = false)
{
    internal bool ChangesHistory => HistoryDays != null || RecheckWorkouts;
}

// Closed intervals of calendar dates, including successful reads with no data.
internal sealed record SyncRange(DateOnly From, DateOnly Through)
{
    internal int Days => Through.DayNumber - From.DayNumber + 1;

    internal SyncRange[] Include(IEnumerable<SyncRange> previous, DateOnly oldest)
    {
        var result = new List<SyncRange>();
        foreach (var range in previous.Append(this).Where(r => r.Through >= oldest).OrderBy(r => r.From))
        {
            if (result.Count == 0 || result[^1].Through.AddDays(1) < range.From)
                result.Add(range.From < oldest ? range with { From = oldest } : range);
            else if (range.Through > result[^1].Through)
                result[^1] = result[^1] with { Through = range.Through };
        }
        return [.. result];
    }

    internal SyncRange? LatestGap(SyncRange[] covered, int limit)
    {
        var end = Through;
        for (var i = covered.Length - 1; i >= 0; i--)
        {
            if (covered[i].From > end) continue;
            if (covered[i].Through < end) return Gap(covered[i].Through.AddDays(1));
            end = covered[i].From.AddDays(-1);
            if (end < From) return null;
        }
        return Gap(From);

        SyncRange Gap(DateOnly after) => new(DateOnly.FromDayNumber(
            Math.Max(Math.Max(From.DayNumber, after.DayNumber), end.DayNumber - limit + 1)), end);
    }

    internal (SyncRange Range, HashSet<string> Streams)? NextBatch(
        IReadOnlyDictionary<string, SyncRange[]> coverage, HashSet<string> eligible)
    {
        // Workouts are inexpensive compared with minute heart rate. Finish their log first.
        if (eligible.Contains("exercise") && LatestGap(coverage["exercise"], 14) is { } workouts)
            return (workouts, ["exercise"]);

        // ECG supports only a lower bound; splitting it would read all newer events on every batch.
        if (eligible.Contains("electrocardiogram") && LatestGap(coverage["electrocardiogram"], Days) is { } ecg)
            return (ecg, ["electrocardiogram"]);

        var gaps = eligible.Select(type => (Type: type, Gap: LatestGap(coverage[type], 28)))
            .Where(item => item.Gap != null).OrderByDescending(item => item.Gap!.Through).ToArray();
        if (gaps.Length == 0) return null;
        var end = gaps[0].Gap!.Through;
        var latest = gaps.TakeWhile(item => item.Gap!.Through == end).ToArray();
        var start = latest.Max(item => item.Gap!.From);
        return (new(start, end), latest.Select(item => item.Type).ToHashSet(StringComparer.Ordinal));
    }
}
