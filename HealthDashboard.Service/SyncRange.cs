namespace HealthDashboard;

internal sealed record SourceSyncRequest(int? HistoryDays = null)
{
    internal bool Valid => HistoryDays is null or 0 or (>= HealthAccounts.DefaultDays and <= HealthAccounts.MaxDays);
}

internal sealed record SyncRequest(int? HistoryDays = null, bool RecheckWorkouts = false, bool ResumeHistory = false)
{
    internal bool ChangesHistory => HistoryDays != null || RecheckWorkouts;
}

// Closed intervals of calendar dates, including successful reads with no data.
internal sealed record SyncRange(DateOnly From, DateOnly Through)
{
    internal int Days => Through.DayNumber - From.DayNumber + 1;

    internal static (DateOnly? From, DateOnly? Through, int Checked) Progress(SyncRange[]? coverage, DateOnly today, int days)
    {
        var oldest = today.AddDays(1 - days);
        (DateOnly? From, DateOnly? Through, int Checked) result = default;
        foreach (var range in coverage ?? [])
        {
            if (range.Through < oldest || range.From > today) continue;
            var from = range.From < oldest ? oldest : range.From;
            var through = range.Through > today ? today : range.Through;
            // Show only the most recent continuous interval; earlier islands count toward progress.
            result = (from, through, result.Checked + through.DayNumber - from.DayNumber + 1);
        }
        return result;
    }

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

        // Checkpoint one parallel group at a time. Minute estimates depend on the daily streams.
        var gaps = eligible.Where(type => type != "cardio estimate")
            .Select(type => (Type: type, Gap: LatestGap(coverage[type], 28)))
            .Where(item => item.Gap != null).OrderByDescending(item => item.Gap!.Through).ToArray();
        if (gaps.Length == 0)
            return eligible.Contains("cardio estimate") && LatestGap(coverage["cardio estimate"], 6) is { } cardio
                ? (cardio, ["cardio estimate"]) : null;
        var end = gaps[0].Gap!.Through;
        var latest = gaps.TakeWhile(item => item.Gap!.Through == end).Take(3).ToArray();
        var start = latest.Max(item => item.Gap!.From);
        return (new(start, end), latest.Select(item => item.Type).ToHashSet(StringComparer.Ordinal));
    }
}
