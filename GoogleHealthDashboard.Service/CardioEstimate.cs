using System.Net.Http.Json;

namespace GoogleHealthDashboard;

internal sealed partial record HealthDay
{
    public double? EstimatedCardioLoad { get; init; }
    public double? EstimatedWorkoutLoad { get; init; }
    public int? LoadObservedMinutes { get; init; }
    public double? LoadMaxBpm { get; init; }
}

internal sealed partial class GoogleHealthClient
{
    private enum Movement : byte { Unknown, Stationary, Steps, Workout, Consumed }

    internal async Task ReadCardioEstimateAsync(string accessToken, DateOnly start, DateOnly end, TimeZoneInfo zone,
        HealthDay[] days, CancellationToken ct, WorkoutSummary[]? previousWorkouts = null)
    {
        ct.ThrowIfCancellationRequested();
        var maxima = days.Select(d => d.Date >= start && d.Date < end ? LoadMaximum(d) : null).ToArray();
        var estimates = new (int Minutes, double? Total, double? Workout)[days.Length];

        // Six consecutive eligible days fit a 10,000-minute page even across a fall-back.
        for (var until = 0; until < days.Length;)
        {
            var first = until++;
            if (maxima[first] == null) continue;
            while (until < days.Length && until - first < 6 && maxima[until] != null &&
                days[until].Date == days[until - 1].Date.AddDays(1)) until++;

            var startTime = MidnightUtc(days[first].Date, zone);
            var endTime = MidnightUtc(days[until - 1].Date.AddDays(1), zone);
            if (startTime >= endTime) continue;
            var movement = new Movement[(int)(endTime - startTime).TotalMinutes];
            await ReadLoadMinutesAsync(accessToken, startTime, endTime, pulse: false, (minute, steps) =>
            {
                if (steps > 0) movement[minute] = Movement.Steps;
                else if (movement[minute] == Movement.Unknown) movement[minute] = Movement.Stationary;
            }, ct);

            // A session can cross a local midnight or a request boundary. Union all overlapping intervals.
            foreach (var workout in (previousWorkouts ?? []).Concat(days.SelectMany(d => d.Workouts ?? [])))
            {
                if (workout.StartTime is not { } stamp || workout.ElapsedSeconds is not { } seconds ||
                    !double.IsFinite(seconds) || seconds <= 0) continue;
                var offset = (stamp - startTime).TotalSeconds;
                var lo = (int)Math.Clamp(Math.Floor(offset / 60), 0, movement.Length);
                var hi = (int)Math.Clamp(Math.Ceiling((offset + seconds) / 60), 0, movement.Length);
                Array.Fill(movement, Movement.Workout, lo, hi - lo);
            }
            // Index by elapsed UTC minute, not clock time: a repeated local hour has two sets of samples.
            var dayIndex = new int[movement.Length];
            var cursor = 0;
            for (var i = first; i < until; i++)
            {
                var next = (int)(MidnightUtc(days[i].Date.AddDays(1), zone) - startTime).TotalMinutes;
                Array.Fill(dayIndex, i, cursor, next - cursor);
                // No recorded session is different from a recorded session without any measured pulse.
                if (days[i].Workouts is not { Length: > 0 } &&
                    Array.IndexOf(movement, Movement.Workout, cursor, next - cursor) < 0)
                    estimates[i].Workout = 0;
                cursor = next;
            }

            await ReadLoadMinutesAsync(accessToken, startTime, endTime, pulse: true, (minute, bpm) =>
            {
                var evidence = movement[minute];
                if (bpm == 0 || evidence == Movement.Consumed) return;
                movement[minute] = Movement.Consumed;
                var i = dayIndex[minute];
                // Wear coverage includes every distinct pulse minute, even when movement is unknown.
                estimates[i].Minutes++;
                if (evidence == Movement.Unknown) return;
                estimates[i].Total ??= 0;
                if (evidence == Movement.Stationary) return;

                // Estimate from arXiv:2508.11613v2 §1.2; midpoint exponent and approximate light weighting.
                var rest = days[i].RestingBpm!.Value;
                var x = Math.Clamp((bpm - rest) / (maxima[i]!.Value - rest), 0, 1);
                var load = x < .30 ? 0 : .64 * x * Math.Exp(1.795 * x) * (x < .40 ? .70 : 1);
                estimates[i].Total += load;
                if (evidence == Movement.Workout)
                    estimates[i].Workout = (estimates[i].Workout ?? 0) + load;
            }, ct);
        }

        ct.ThrowIfCancellationRequested();
        for (var i = 0; i < days.Length; i++)
        {
            if (days[i].Date < start || days[i].Date >= end) continue;
            var (minutes, total, workout) = estimates[i];
            days[i] = days[i] with
            {
                EstimatedCardioLoad = total,
                EstimatedWorkoutLoad = total.HasValue ? workout : null,
                LoadObservedMinutes = minutes > 0 ? minutes : null,
                LoadMaxBpm = total.HasValue ? maxima[i] : null
            };
        }
    }

    private static double? LoadMaximum(HealthDay day)
    {
        var peak = day.HeartZones?.FirstOrDefault(z => z?.HeartRateZoneType == "PEAK");
        if (day.RestingBpm is not > 0 || peak == null || peak.MinBeatsPerMinute <= day.RestingBpm) return null;
        var rest = day.RestingBpm.Value;
        // Treat an open-ended peak zone (220+ bpm) as a sentinel; peak begins at approximately 85% HRR.
        var max = peak.MaxBeatsPerMinute >= 220
            ? rest + (peak.MinBeatsPerMinute - rest) / .85
            : peak.MaxBeatsPerMinute;
        return max is >= 100 and < 220 && max > peak.MinBeatsPerMinute ? max : null;
    }

    private Task ReadLoadMinutesAsync(string token, DateTimeOffset startTime, DateTimeOffset endTime, bool pulse,
        Action<int, double> merge, CancellationToken ct)
    {
        var (type, field) = pulse ? ("heart-rate", "heartRate(beatsPerMinuteAvg)") : ("steps", "steps(countSum)");
        var url = $"users/me/dataTypes/{type}/dataPoints:rollUp?fields=nextPageToken,rollupDataPoints(startTime,{field})";
        var range = new { startTime, endTime };
        return ReadPagesAsync<Hour>(token, pageToken => new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new { range, windowSize = "60s", pageSize = 10000, pageToken }, options: Json)
        }, point =>
        {
            if (point.StartTime < startTime || point.StartTime >= endTime) return;
            var ticks = (point.StartTime - startTime).Ticks;
            if (ticks % TimeSpan.TicksPerMinute != 0) throw InvalidResponse();
            if (Value(pulse ? point.HeartRate?.BeatsPerMinuteAvg : point.Steps?.CountSum) is { } value)
                merge((int)(ticks / TimeSpan.TicksPerMinute), value);
        }, ct);
    }
}
