using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace GoogleHealthDashboard.Tests;

public sealed class CardioEstimateTests
{
    private static readonly DateTimeOffset Start = new(2026, 3, 7, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeZoneInfo Pacific = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");

    [Fact]
    public async Task JoinsPagedMinutesOnceAndAppliesThresholdsOnlyWithMovement()
    {
        using var http = Fake((pulse, first, end, token) =>
        {
            Assert.Equal(Start, first);
            Assert.Equal(Start.AddDays(1), end);
            return (pulse, token) switch
            {
                (false, null) => Page(false, first, "steps+2=", (0, 1), (1, 0), (2, 1), (4, 8), (6, 1), (7, 1), (1440, 1)),
                (false, "steps+2=") => Page(false, first, null, (1, 10), (3, 1), (5, 0), (8, null), (9, 1), (10, 1)),
                (true, null) => Page(true, first, "hr+2=", (1440, 155), (6, 120), (5, 158), (4, 190), (3, 100), (2, 99), (1, 90)),
                (true, "hr+2=") => Page(true, first, null, (1, 90), (0, 89.99), (7, null), (8, 130), (9, 0), (11, 120)),
                _ => throw new InvalidOperationException()
            };
        });
        HealthDay[] days = [Day(Start)];
        await Read(http, days);

        var day = days[0];
        Assert.Equal(9, day.LoadObservedMinutes);
        Assert.Equal(160, day.LoadMaxBpm);
        Assert.Equal(125, day.MaxBpm);
        // 30%, 39%, 40%, capped 100%, and 60% HRR earn load. A measured stationary minute does not.
        Assert.Equal(6.086863765592029, day.EstimatedCardioLoad!.Value, 10);
        Assert.Equal(0, day.EstimatedWorkoutLoad);
    }

    [Fact]
    public async Task SparseStepBucketsLimitLoadButNotPulseWearCoverage()
    {
        using var http = Fake((pulse, first, _, _) =>
        {
            var points = pulse
                ? Enumerable.Range(0, 720).Select(i => (i, (double?)110))
                : Enumerable.Range(0, 180).Select(i => (4 * i, (double?)1));
            return Page(pulse, first, null, points.ToArray());
        });
        HealthDay[] days = [Day(Start)];
        await Read(http, days);

        Assert.Equal(720, days[0].LoadObservedMinutes);
        Assert.Equal(180 * .7851077706360207, days[0].EstimatedCardioLoad!.Value, 9);
    }

    [Fact]
    public async Task UnionsTimedWorkoutsAcrossMidnightAndKeepsBothFallBackHours()
    {
        var start = new DateTimeOffset(2026, 10, 31, 7, 0, 0, TimeSpan.Zero);
        using var http = Fake((pulse, first, end, _) =>
        {
            Assert.Equal(start, first);
            Assert.Equal(start.AddHours(49), end);
            return pulse
                ? Page(true, first, null, (1439, 110), (1440, 120), (1441, 120), (1515, 120), (1575, 120))
                : Page(false, first, null, (1440, 13), (1441, 0), (1515, 0), (1575, 1));
        });
        HealthDay[] days =
        [
            Day(start) with { Workouts = [Workout(start.AddMinutes(1439.5), 90)] },
            Day(start.AddDays(1)) with
            {
                HeartZones = [new("PEAK", 162, 220)],
                Workouts = [Workout(start.AddMinutes(1440), 60), Workout(start.AddMinutes(1514.5), 90)]
            }
        ];
        await Read(http, days, Pacific);

        const double halfReserve = .7851077706360207;
        Assert.Equal(1, days[0].LoadObservedMinutes);
        Assert.Equal(halfReserve, days[0].EstimatedWorkoutLoad!.Value, 10);
        Assert.Equal(180, days[1].LoadMaxBpm);
        Assert.Equal(4, days[1].LoadObservedMinutes);
        Assert.Equal(3 * halfReserve, days[1].EstimatedCardioLoad!.Value, 10);
        Assert.Equal(2 * halfReserve, days[1].EstimatedWorkoutLoad!.Value, 10);
    }

    [Fact]
    public async Task SkipsIneligibleDaysAndDistinguishesZeroFromMissingCoverage()
    {
        var spring = Start.AddDays(1).AddHours(8);
        var stale = Day(Start) with { EstimatedCardioLoad = 42, EstimatedWorkoutLoad = 10, LoadObservedMinutes = 60, LoadMaxBpm = 175 };
        HealthDay[] days =
        [
            stale with { RestingBpm = null },
            Day(spring) with { Workouts = [Workout(spring, null), Workout(null, 60), Workout(spring.AddHours(1), 60)] },
            Day(Start.AddDays(2)) with { HeartZones = [new("VIGOROUS", 120, 150)] },
            stale with { Date = DateOnly.FromDateTime(Start.AddDays(3).Date) },
            Day(Start.AddDays(4)) with { HeartZones = [new("PEAK", 210, 255)] },
            Day(Start.AddDays(5)) with { HeartZones = [new("PEAK", 150, 140)] }
        ];
        using var http = Fake((pulse, first, end, _) =>
        {
            if (first == spring)
            {
                Assert.Equal(first.AddHours(23), end);
                return Page(pulse, first, null, (0, pulse ? 150 : 0));
            }
            Assert.Equal(Start.AddDays(3).AddHours(7), first);
            Assert.Equal(first.AddHours(24), end);
            return Page(pulse, first, null, (pulse ? 1 : 0, pulse ? 120 : 5));
        });
        await Read(http, days, Pacific);

        Assert.Equal(0, days[1].EstimatedCardioLoad);
        Assert.Equal(1, days[1].LoadObservedMinutes);
        Assert.Null(days[1].EstimatedWorkoutLoad);
        Assert.Equal(1, days[3].LoadObservedMinutes);
        Assert.All(days.Where(d => d != days[1]), d =>
        {
            Assert.Null(d.EstimatedCardioLoad);
            Assert.Null(d.EstimatedWorkoutLoad);
            if (d != days[3]) Assert.Null(d.LoadObservedMinutes);
            Assert.Null(d.LoadMaxBpm);
        });
    }

    [Fact]
    public async Task InvalidLastPagePreservesCachedEstimatesEvenForEarlierWindows()
    {
        var days = Enumerable.Range(0, 7).Select(i => Day(Start.AddDays(i)) with { EstimatedCardioLoad = 25 }).ToArray();
        days[5] = days[5] with { Workouts = [Workout(Start.AddDays(6).AddSeconds(-30), 90)] };
        var before = days.ToArray();
        using var http = Fake((pulse, first, end, token) =>
        {
            if (first == Start)
            {
                Assert.Equal(Start.AddDays(6), end);
                return Page(pulse, first, null, (0, pulse ? 130 : 15));
            }
            Assert.Equal(Start.AddDays(6), first);
            Assert.Equal(Start.AddDays(7), end);
            if (!pulse) return "{}";
            return token == null ? Page(true, first, "next", (0, 120)) : Page(true, first, null, (1, -1));
        });
        await Assert.ThrowsAsync<InvalidDataException>(() => Read(http, days));
        Assert.Equal(before, days);
    }

    private static HealthDay Day(DateTimeOffset stamp) => new(DateOnly.FromDateTime(stamp.Date), RestingBpm: 60)
    {
        MaxBpm = 125, HeartZones = [new("PEAK", 150, 160)]
    };

    private static WorkoutSummary Workout(DateTimeOffset? start, double? elapsed) =>
        new("CYCLING", 0, 1, elapsed, null, null, null, null, null, null, null, null, null, null,
            null, null, null, null, null, null, null, null, null) { StartTime = start };

    private static Task Read(HttpClient http, HealthDay[] days, TimeZoneInfo? zone = null) =>
        new GoogleHealthClient(http).ReadCardioEstimateAsync("sample", days[0].Date, days[^1].Date.AddDays(1),
            zone ?? TimeZoneInfo.Utc, days, CancellationToken.None);

    private static string Page(bool pulse, DateTimeOffset first, string? nextPageToken, params (int Minute, double? Value)[] points) =>
        JsonSerializer.Serialize(new
        {
            nextPageToken,
            rollupDataPoints = points.Select(p => new
            {
                startTime = first.AddMinutes(p.Minute),
                heartRate = pulse ? new { beatsPerMinuteAvg = p.Value } : null,
                steps = pulse ? null : new { countSum = p.Value?.ToString(CultureInfo.InvariantCulture) }
            })
        });

    private delegate string Respond(bool pulse, DateTimeOffset first, DateTimeOffset end, string? token);
    private static HttpClient Fake(Respond respond) =>
        new(new Handler(respond)) { BaseAddress = new Uri("https://health.googleapis.com/v4/") };

    private sealed class Handler(Respond respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("Bearer sample", request.Headers.Authorization?.ToString());
            var pulse = request.RequestUri!.AbsolutePath switch
            {
                "/v4/users/me/dataTypes/heart-rate/dataPoints:rollUp" => true,
                "/v4/users/me/dataTypes/steps/dataPoints:rollUp" => false,
                _ => throw new InvalidOperationException()
            };
            var field = pulse ? "heartRate(beatsPerMinuteAvg)" : "steps(countSum)";
            Assert.Equal($"nextPageToken,rollupDataPoints(startTime,{field})", HttpUtility.ParseQueryString(request.RequestUri.Query)["fields"]);
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(ct));
            var root = body.RootElement;
            Assert.Equal("60s", root.GetProperty("windowSize").GetString());
            Assert.InRange(root.GetProperty("pageSize").GetInt32(), 1, 10000);
            var range = root.GetProperty("range");
            var json = respond(pulse, range.GetProperty("startTime").GetDateTimeOffset(),
                range.GetProperty("endTime").GetDateTimeOffset(), root.TryGetProperty("pageToken", out var token) ? token.GetString() : null);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
    }
}
