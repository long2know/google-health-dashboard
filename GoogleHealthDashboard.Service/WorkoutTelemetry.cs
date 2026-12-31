using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Xml;

namespace GoogleHealthDashboard;

internal sealed record WorkoutTelemetry(WorkoutSample[] Samples, double? MaxBpm, double[][][] Segments, string? Warning = null)
{
    internal static double? ValidBpm(double? value) => value is > 0 and < 255 ? value : null;
}

internal sealed partial class GoogleHealthClient
{
    private const int MaxWorkoutSamples = 4096;
    private const int MaxPulseWindows = 1440;
    private sealed record WorkoutPulse(DateTimeOffset? StartTime = null, DateTimeOffset? EndTime = null, Pulse? HeartRate = null);

    internal async Task<WorkoutTelemetry> ReadTelemetryAsync(string accessToken, WorkoutSummary workout,
        bool location, bool metrics, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        List<WorkoutSample> points = [];
        double[][][] segments = [];
        var failures = new List<string>();
        if (location && workout.HasGps != false && workout.Id is { } id && WorkoutSummary.IsId(id))
        {
            var tcx = new TcxSamples(workout, metrics);
            try
            {
                segments = (await WorkoutRoute.ReadTcxAsync(http, accessToken, id, tcx, ct)).Segments;
                points = tcx.Points;
            }
            catch (Exception e) when (StreamUnavailable(e)) { failures.Add("route"); }
        }

        ct.ThrowIfCancellationRequested();
        var maxBpm = points.Max(p => p.Bpm);
        var averages = new Dictionary<double, double>();
        if (metrics && maxBpm == null && workout.StartTime is { } stamp && workout.ElapsedSeconds is double elapsed &&
            elapsed is > 0 and <= 14 * 86400 && elapsed <= (DateTimeOffset.MaxValue - stamp).TotalSeconds)
        {
            Operation = "workout heart rate";
            var start = stamp.UtcDateTime;
            var end = start.AddSeconds(elapsed);
            var range = new { startTime = start, endTime = end };
            var windowSize = FormattableString.Invariant($"{Math.Max(5, Math.Ceiling(elapsed / MaxPulseWindows))}s");
            try
            {
                await ReadPagesAsync<WorkoutPulse>(accessToken, pageToken =>
                    new HttpRequestMessage(HttpMethod.Post, "users/me/dataTypes/heart-rate/dataPoints:rollUp")
                    {
                        Content = JsonContent.Create(new { range, windowSize, pageSize = MaxPulseWindows, pageToken }, options: Json)
                    }, bucket =>
                    {
                        ct.ThrowIfCancellationRequested();
                        if (bucket.StartTime is not { } time || time < start || time >= end ||
                            bucket.EndTime is { } until && (until <= time || until > end)) return;
                        if (WorkoutTelemetry.ValidBpm(bucket.HeartRate?.BeatsPerMinuteAvg) is { } bpm)
                        {
                            var seconds = (time - start).TotalSeconds;
                            if (averages.Count >= MaxPulseWindows && !averages.ContainsKey(seconds)) throw InvalidResponse();
                            averages[seconds] = bpm;
                        }
                        if (WorkoutTelemetry.ValidBpm(bucket.HeartRate?.BeatsPerMinuteMax) is { } peak)
                            maxBpm = Math.Max(maxBpm ?? 0, peak);
                    }, ct);
            }
            catch (Exception e) when (StreamUnavailable(e)) { failures.Add("heart rate"); }
        }
        ct.ThrowIfCancellationRequested();
        return new(MergeSamples(points, averages), maxBpm, segments, failures.Count == 0 ? null :
            $"Could not read Google {string.Join(" or ", failures)} for this workout. Check permissions or try again later.");
    }

    private static bool StreamUnavailable(Exception e) =>
        e is HttpRequestException { StatusCode: not HttpStatusCode.Unauthorized } or InvalidDataException or
            IOException or XmlException or JsonException or OperationCanceledException { InnerException: TimeoutException };

    private static WorkoutSample[] MergeSamples(List<WorkoutSample> points, Dictionary<double, double> averages)
    {
        if (averages.Count == 0 && points.Count <= MaxWorkoutSamples) return points.ToArray();

        // Keep the first and last TCX readings and reserve room for sparse, independently timed HR buckets.
        var keep = Math.Min(points.Count, MaxWorkoutSamples - averages.Count);
        var samples = new SortedDictionary<double, WorkoutSample>();
        for (var i = 0; i < keep; i++)
        {
            var point = points[i * (points.Count - 1) / Math.Max(1, keep - 1)];
            samples[point.Seconds] = point;
        }
        foreach (var (seconds, bpm) in averages)
            samples[seconds] = samples.TryGetValue(seconds, out var point)
                ? point with { Bpm = bpm } : new WorkoutSample(seconds, Bpm: bpm);
        return samples.Values.ToArray();
    }
}
