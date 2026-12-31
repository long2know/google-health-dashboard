using System.Globalization;

namespace GoogleHealthDashboard;

internal sealed partial record HealthDay
{
    public double? MainSleepMinutes { get; init; }
    public double? TimeInBedMinutes { get; init; }
    public double? TimeToSleepMinutes { get; init; }
    public double? AwakeMinutes { get; init; }
    public double? RemMinutes { get; init; }
    public double? LightMinutes { get; init; }
    public double? DeepMinutes { get; init; }
    public double? SleepEfficiency { get; init; }
    public MainSleepSession? SleepSession { get; init; }
    public AdditionalSleep[]? OtherSleeps { get; init; }
}

internal sealed record MainSleepSession(DateTime? Bedtime, DateTime WakeTime, bool Nap, bool Classic,
    bool Processing, double? RestlessMinutes, SleepBand[]? Stages);
internal sealed record AdditionalSleep(DateTime? Bedtime, DateTime WakeTime, bool Nap, double? Minutes);

// Elapsed minutes from the start instant, not wall-clock differences across an offset change.
internal sealed record SleepBand(string Type, double Start, double End);

internal sealed partial class GoogleHealthClient
{
    internal async Task ReadSleepAsync(string accessToken, DateOnly start, DateOnly end, HealthDay[] days, CancellationToken ct)
    {
        const string fields = "nextPageToken,dataPoints(dataPointName,sleep(type," +
            "interval(civilStartTime,civilEndTime,startTime,endTime,startUtcOffset,endUtcOffset)," +
            "metadata(mainSleep,nap,processed,stagesStatus)," +
            "summary(minutesAsleep,minutesInSleepPeriod,minutesToFallAsleep,minutesAwake,stagesSummary(type,minutes))," +
            "stages(type,startTime,endTime)))";
        var filter = FormattableString.Invariant($"sleep.interval.civil_end_time >= \"{start:yyyy-MM-dd}\" AND sleep.interval.civil_end_time < \"{end:yyyy-MM-dd}\"");
        var url = $"users/me/dataTypes/sleep/dataPoints:reconcile?filter={Uri.EscapeDataString(filter)}&pageSize=25&fields={fields}";
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sessions = new List<SleepLog>?[days.Length];
        await ReadPagesAsync<SleepPoint>(accessToken, token => GetPage(url, token), point =>
        {
            var sleep = point.Sleep ?? throw InvalidResponse();
            if (sleep.Summary == null && sleep.Stages is not { Length: > 0 } && sleep.Metadata?.Processed != false) return;
            if (point.DataPointName is { Length: > 0 } id && !seen.Add(id)) return;
            var date = DateOnly.FromDateTime(sleep.WakeTime);
            if (date < start || date >= end) return;
            (sessions[date.DayNumber - start.DayNumber] ??= []).Add(sleep);
        }, ct);

        for (var i = 0; i < days.Length; i++)
            days[i] = WithSleep(days[i], sessions[i]);
    }

    private static HealthDay WithSleep(HealthDay day, List<SleepLog>? sessions)
    {
        double? total = null;
        foreach (var log in sessions ?? [])
            if (Value(log.Summary?.MinutesAsleep) is { } minutes) total = (total ?? 0) + minutes;

        // Prefer Google's designation. Without it, prefer the longest staged sleep, then the longest sleep.
        var main = sessions?.OrderByDescending(s => s.Metadata?.MainSleep == true)
            .ThenByDescending(s => !s.Nap)
            .ThenByDescending(s => s.HasStages)
            .ThenByDescending(s => s.InBed ?? s.Summary?.MinutesAsleep)
            .ThenBy(s => s.WakeTime).First();
        var summary = main?.Summary;
        var asleep = Value(summary?.MinutesAsleep);
        var inBed = main?.InBed;
        var bands = new List<SleepBand>();
        var totals = new Dictionary<string, double>();
        var interval = main?.Interval;
        var origin = interval?.StartTime;
        foreach (var stage in (main?.Stages ?? []).OrderBy(s => s.StartTime))
        {
            origin ??= stage.StartTime;
            if (stage.Type is not ("AWAKE" or "REM" or "LIGHT" or "DEEP" or "ASLEEP" or "RESTLESS")) continue;
            var length = (stage.EndTime - stage.StartTime).TotalMinutes;
            if (length <= 0 || stage.StartTime < origin || stage.EndTime > interval?.EndTime)
                throw InvalidResponse();
            totals[stage.Type] = totals.GetValueOrDefault(stage.Type) + length;
            var offset = (stage.StartTime - origin.Value).TotalMinutes;
            if (bands.Count > 0 && offset < bands[^1].End) throw InvalidResponse();
            bands.Add(new SleepBand(stage.Type, offset, (stage.EndTime - origin.Value).TotalMinutes));
        }
        // Summary minutes take precedence over raw segment lengths. Short awakenings overlap stages.
        foreach (var stage in summary?.StagesSummary ?? [])
            if (Value(stage.Minutes) is { } minutes) totals[stage.Type] = minutes;
        double? Stage(string type) => totals.TryGetValue(type, out var minutes) ? minutes : null;

        var classic = main?.Type == "CLASSIC" || totals.ContainsKey("ASLEEP") || totals.ContainsKey("RESTLESS");
        return day with
        {
            SleepMinutes = total,
            MainSleepMinutes = asleep,
            TimeInBedMinutes = inBed,
            TimeToSleepMinutes = Value(summary?.MinutesToFallAsleep),
            AwakeMinutes = Value(summary?.MinutesAwake) ?? Stage("AWAKE"),
            RemMinutes = Stage("REM"),
            LightMinutes = Stage("LIGHT"),
            DeepMinutes = Stage("DEEP"),
            SleepEfficiency = inBed > 0 && asleep <= inBed ? 100 * asleep / inBed : null,
            SleepSession = main == null ? null : new MainSleepSession(main.Bedtime, main.WakeTime, main.Nap,
                classic, main.Metadata?.Processed == false, Stage("RESTLESS"), bands.Count == 0 ? null : [.. bands]),
            OtherSleeps = sessions is not { Count: > 1 } ? null : sessions.Where(s => !ReferenceEquals(s, main))
                .OrderBy(s => s.WakeTime).Select(s => new AdditionalSleep(s.Bedtime, s.WakeTime, s.Nap, s.Summary?.MinutesAsleep)).ToArray()
        };
    }

    private sealed record SleepPoint(string? DataPointName = null, SleepLog? Sleep = null);
    private sealed record SleepLog(SleepWindow Interval, string? Type = null, SleepFlags? Metadata = null,
        SleepTotals? Summary = null, SleepStageData[]? Stages = null)
    {
        internal bool Nap => Metadata?.Nap == true || Metadata?.StagesStatus == "REJECTED_NAP";
        internal bool HasStages => Type == "STAGES" || Stages?.Any(s => s.Type is "REM" or "LIGHT" or "DEEP") == true
            || Summary?.StagesSummary?.Any(s => s.Type is "REM" or "LIGHT" or "DEEP") == true;
        internal double? InBed => Value(Summary?.MinutesInSleepPeriod ?? (Interval.EndTime - Interval.StartTime)?.TotalMinutes);
        internal DateTime? Bedtime => SleepLocal(Interval.CivilStartTime, Interval.StartTime, Interval.StartUtcOffset);
        internal DateTime WakeTime => SleepLocal(Interval.CivilEndTime, Interval.EndTime, Interval.EndUtcOffset) ?? throw InvalidResponse();
    }

    private sealed record SleepFlags(bool? MainSleep = null, bool? Nap = null, bool? Processed = null, string? StagesStatus = null);
    private sealed record SleepTotals(long? MinutesAsleep = null, long? MinutesInSleepPeriod = null,
        long? MinutesToFallAsleep = null, long? MinutesAwake = null, SleepStageTotal[]? StagesSummary = null);
    private sealed record SleepStageTotal(string Type, long? Minutes = null);
    private sealed record SleepStageData(string Type, DateTimeOffset StartTime, DateTimeOffset EndTime);
    private sealed record SleepWindow(SleepCivil? CivilStartTime = null, SleepCivil? CivilEndTime = null,
        DateTimeOffset? StartTime = null, DateTimeOffset? EndTime = null, string? StartUtcOffset = null, string? EndUtcOffset = null);
    private sealed record SleepCivil(CivilDate Date, SleepClock? Time = null);
    private sealed record SleepClock(int Hours = 0, int Minutes = 0, int Seconds = 0);

    private static DateTime? SleepLocal(SleepCivil? civil, DateTimeOffset? instant, string? offset)
    {
        try
        {
            if (civil != null)
            {
                var time = civil.Time ?? new SleepClock();
                return civil.Date.ToDateOnly().ToDateTime(new TimeOnly(time.Hours, time.Minutes, time.Seconds));
            }
            if (instant == null || offset == null) return null;
            if (!offset.EndsWith('s') || !int.TryParse(offset.AsSpan(..^1), NumberStyles.AllowLeadingSign,
                CultureInfo.InvariantCulture, out var seconds) || Math.Abs((long)seconds) > 18 * 3600)
                throw InvalidResponse();
            return DateTime.SpecifyKind(instant.Value.UtcDateTime.AddSeconds(seconds), DateTimeKind.Unspecified);
        }
        catch (ArgumentOutOfRangeException) { throw InvalidResponse(); }
    }
}
