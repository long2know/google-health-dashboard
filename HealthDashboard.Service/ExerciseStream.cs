using System.Globalization;
using System.Text.Json.Serialization;

namespace HealthDashboard;

internal sealed partial record HealthDay
{
    public double? WorkoutCount { get; init; }
    public double? WorkoutMinutes { get; init; }
    public double? WorkoutDistanceMeters { get; init; }
    public double? WorkoutCalories { get; init; }
    public double? RunningDistanceMeters { get; init; }
    public double? RunningMinutes { get; init; }
    public WorkoutSummary[]? Workouts { get; init; }
}

internal sealed record WorkoutSummary(
    string Type, int StartMinute, double? ActiveSeconds, double? ElapsedSeconds, double? DistanceMeters,
    double? Calories, double? AverageBpm, double? Steps, double? ElevationGainMeters, double? PaceSecondsPerKm,
    double? SpeedKph, double? Cadence, double? StrideMeters, WorkoutSplit[]? Splits,
    double? LightSeconds, double? ModerateSeconds, double? VigorousSeconds, double? PeakSeconds,
    double? ActiveZoneMinutes, double? RunVo2Max, double? SwimLengths, double? GroundContactMs, double? VerticalOscillationCm)
{
    public string? Id { get; init; }
    public bool? HasGps { get; init; }
    public DateTimeOffset? StartTime { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Source { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public WorkoutLinks? SourceLinks { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? EndurainName { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StravaName { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? EndurainAverageBpm { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public double? MaxBpm { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Match { get; init; }
    public bool IsRun => Type is "RUNNING" or "TRAIL_RUN" or "TRACK_RUN" or "INCLINE_RUN" or "STROLLER_RUN"
        or "ULTRA_RUNNING" or "SKYRUNNING" or "TREADMILL";
    internal double? DurationSeconds => ActiveSeconds ?? ElapsedSeconds;

    internal static bool IsId(string? value) => value is { Length: > 0 and <= 19 } && value.All(char.IsAsciiDigit);
}

internal sealed record WorkoutSplit(double? ActiveSeconds, double? ElapsedSeconds, double? DistanceMeters,
    double? PaceSecondsPerKm, double? AverageBpm);

internal sealed partial class GoogleHealthClient
{
    internal async Task<Func<HealthDay, HealthDay>> ReadExerciseAsync(string accessToken, DateOnly start, DateOnly end,
        CancellationToken ct)
    {
        // The availability flag is part of the summary. GPS tracks are a separate, on-demand read.
        const string splitFields = "(activeDuration,startTime,endTime,metricsSummary(distanceMillimeters," +
            "averagePaceSecondsPerMeter,averageHeartRateBeatsPerMinute))";
        const string fields = "nextPageToken,dataPoints(dataPointName,exercise(exerciseType,activeDuration,exerciseMetadata(hasGps)," +
            "interval(civilStartTime,startTime,startUtcOffset,endTime),metricsSummary(distanceMillimeters," +
            "caloriesKcal,steps,averageHeartRateBeatsPerMinute,elevationGainMillimeters,averagePaceSecondsPerMeter," +
            "averageSpeedMillimetersPerSecond,activeZoneMinutes,runVo2Max,totalSwimLengths," +
            "heartRateZoneDurations(lightTime,moderateTime,vigorousTime,peakTime)," +
            "mobilityMetrics(avgCadenceStepsPerMinute,avgStrideLengthMillimeters,avgGroundContactTimeDuration,avgVerticalOscillationMillimeters))," +
            "splitSummaries" + splitFields + ",splits" + splitFields + "))";
        var filter = FormattableString.Invariant($"exercise.interval.civil_start_time >= \"{start:yyyy-MM-dd}\" AND exercise.interval.civil_start_time < \"{end:yyyy-MM-dd}\"");
        var url = $"users/me/dataTypes/exercise/dataPoints:reconcile?filter={Uri.EscapeDataString(filter)}&pageSize=25&fields={fields}";
        var sessions = new List<WorkoutSummary>?[end.DayNumber - start.DayNumber];
        var seen = new HashSet<(DateTimeOffset Start, DateTimeOffset? End, string Type)>();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        await ReadPagesAsync<ExercisePoint>(accessToken, token => GetPage(url, token), point =>
        {
            var exercise = point.Exercise;
            var interval = exercise.Interval;
            var (date, minute) = interval.LocalStart();
            if (date < start || date >= end) return;
            var id = point.ExerciseId();
            if (id != null && !ids.Add(id)) return;
            if (interval.StartTime is { } stamp && !seen.Add((stamp, interval.EndTime, exercise.ExerciseType))) return;
            var index = date.DayNumber - start.DayNumber;
            (sessions[index] ??= []).Add(exercise.Summary(minute) with
            {
                Id = id, HasGps = exercise.ExerciseMetadata?.HasGps, StartTime = interval.StartTime?.ToUniversalTime()
            });
        }, ct);

        return day => WithWorkouts(day, sessions[day.Date.DayNumber - start.DayNumber]);
    }

    internal static HealthDay WithWorkouts(HealthDay day, IEnumerable<WorkoutSummary>? sessions)
    {
        var workouts = sessions?.OrderByDescending(w => w.StartMinute).ToArray();
        if (workouts is { Length: 0 }) workouts = null;
        return day with
        {
            Workouts = workouts,
            WorkoutCount = workouts?.Length,
            WorkoutMinutes = Sum(w => w.DurationSeconds) / 60,
            WorkoutDistanceMeters = Sum(w => w.DistanceMeters),
            WorkoutCalories = Sum(w => w.Calories),
            RunningDistanceMeters = Sum(w => w.IsRun ? w.DistanceMeters : null),
            RunningMinutes = Sum(w => w.IsRun ? w.DurationSeconds : null) / 60
        };

        double? Sum(Func<WorkoutSummary, double?> select)
        {
            if (workouts == null) return null;
            double? sum = null;
            foreach (var workout in workouts)
                if (select(workout) is { } value) sum = Value((sum ?? 0) + value);
            return sum;
        }
    }

    private static double? ExerciseSeconds(string? duration)
    {
        if (duration == null) return null;
        if (!duration.EndsWith('s') || !double.TryParse(duration.AsSpan(..^1), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var seconds)) throw InvalidResponse();
        return Value(seconds);
    }

    private sealed record ExercisePoint(ExerciseSession Exercise, string? DataPointName = null)
    {
        // Keep only the exercise ID, never the user ID or a path supplied by the API.
        internal string? ExerciseId() =>
            DataPointName?.Split('/') is ["users", var user, "dataTypes", "exercise", "dataPoints", var id] &&
            (user == "me" || user.Length > 0 && user.All(char.IsAsciiDigit)) && WorkoutSummary.IsId(id) ? id : null;
    }

    private sealed record ExerciseMetadata(bool? HasGps = null);
    private sealed record ExerciseSession(string ExerciseType, ExerciseInterval Interval, string? ActiveDuration = null,
        ExerciseMetrics? MetricsSummary = null, ExerciseLap?[]? SplitSummaries = null, ExerciseLap?[]? Splits = null,
        ExerciseMetadata? ExerciseMetadata = null)
    {
        internal WorkoutSummary Summary(int minute)
        {
            if (ExerciseType is not { Length: > 0 and <= 64 } ||
                ExerciseType.Any(c => !char.IsAsciiLetterUpper(c) && !char.IsAsciiDigit(c) && c != '_'))
                throw InvalidResponse();
            var metrics = MetricsSummary;
            // Recorded laps and automatic distance splits can describe the same exercise. Don't append both.
            var laps = SplitSummaries is { Length: > 0 } ? SplitSummaries : Splits;
            return new WorkoutSummary(ExerciseType, minute, ExerciseSeconds(ActiveDuration),
                Value((Interval.EndTime - Interval.StartTime)?.TotalSeconds),
                Value(metrics?.DistanceMillimeters) / 1000, Value(metrics?.CaloriesKcal),
                Value(metrics?.AverageHeartRateBeatsPerMinute), Value(metrics?.Steps),
                Value(metrics?.ElevationGainMillimeters) / 1000, Value(metrics?.AveragePaceSecondsPerMeter * 1000),
                Value(metrics?.AverageSpeedMillimetersPerSecond * .0036),
                Value(metrics?.MobilityMetrics?.AvgCadenceStepsPerMinute),
                Value(metrics?.MobilityMetrics?.AvgStrideLengthMillimeters) / 1000,
                laps is { Length: > 0 }
                    ? laps.OrderBy(lap => lap?.StartTime).Select(lap => lap?.Summary() ?? throw InvalidResponse()).ToArray()
                    : null,
                ExerciseSeconds(metrics?.HeartRateZoneDurations?.LightTime),
                ExerciseSeconds(metrics?.HeartRateZoneDurations?.ModerateTime),
                ExerciseSeconds(metrics?.HeartRateZoneDurations?.VigorousTime),
                ExerciseSeconds(metrics?.HeartRateZoneDurations?.PeakTime),
                Value(metrics?.ActiveZoneMinutes), Value(metrics?.RunVo2Max), Value(metrics?.TotalSwimLengths),
                ExerciseSeconds(metrics?.MobilityMetrics?.AvgGroundContactTimeDuration) * 1000,
                Value(metrics?.MobilityMetrics?.AvgVerticalOscillationMillimeters) / 10);
        }
    }

    private sealed record ExerciseMetrics(double? DistanceMillimeters = null, double? CaloriesKcal = null,
        long? Steps = null, long? AverageHeartRateBeatsPerMinute = null, double? ElevationGainMillimeters = null,
        double? AveragePaceSecondsPerMeter = null, double? AverageSpeedMillimetersPerSecond = null,
        ExerciseMobility? MobilityMetrics = null, ExerciseZones? HeartRateZoneDurations = null,
        double? ActiveZoneMinutes = null, double? RunVo2Max = null, double? TotalSwimLengths = null);
    private sealed record ExerciseZones(string? LightTime = null, string? ModerateTime = null,
        string? VigorousTime = null, string? PeakTime = null);
    private sealed record ExerciseMobility(double? AvgCadenceStepsPerMinute = null, long? AvgStrideLengthMillimeters = null,
        string? AvgGroundContactTimeDuration = null, double? AvgVerticalOscillationMillimeters = null);
    private sealed record ExerciseLap(string? ActiveDuration = null, DateTimeOffset? StartTime = null,
        DateTimeOffset? EndTime = null, ExerciseMetrics? MetricsSummary = null)
    {
        internal WorkoutSplit Summary() => new(ExerciseSeconds(ActiveDuration), Value((EndTime - StartTime)?.TotalSeconds),
            Value(MetricsSummary?.DistanceMillimeters) / 1000, Value(MetricsSummary?.AveragePaceSecondsPerMeter * 1000),
            Value(MetricsSummary?.AverageHeartRateBeatsPerMinute));
    }

    private sealed record ExerciseCivilStart(CivilDate Date, ExerciseClock? Time = null);
    private sealed record ExerciseClock(int Hours = 0, int Minutes = 0);
    private sealed record ExerciseInterval(ExerciseCivilStart? CivilStartTime = null, DateTimeOffset? StartTime = null,
        string? StartUtcOffset = null, DateTimeOffset? EndTime = null)
    {
        internal (DateOnly Date, int Minute) LocalStart()
        {
            if (CivilStartTime != null)
            {
                var clock = CivilStartTime.Time ?? new ExerciseClock();
                if (clock.Hours is < 0 or > 23 || clock.Minutes is < 0 or > 59) throw InvalidResponse();
                return (CivilStartTime.Date.ToDateOnly(), clock.Hours * 60 + clock.Minutes);
            }
            if (StartTime == null || StartUtcOffset == null || !StartUtcOffset.EndsWith('s') ||
                !int.TryParse(StartUtcOffset.AsSpan(..^1), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var seconds) || Math.Abs((long)seconds) > 18 * 3600)
                throw InvalidResponse();
            try
            {
                var local = StartTime.Value.UtcDateTime.AddSeconds(seconds);
                return (DateOnly.FromDateTime(local), local.Hour * 60 + local.Minute);
            }
            catch (ArgumentOutOfRangeException) { throw InvalidResponse(); }
        }
    }
}
