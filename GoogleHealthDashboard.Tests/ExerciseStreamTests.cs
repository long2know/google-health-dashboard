using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace GoogleHealthDashboard.Tests;

public sealed class ExerciseStreamTests
{
    private static readonly DateOnly Start = new(2026, 3, 7);

    [Fact]
    public async Task ReconcilesOncePerLocalStartAndRetainsOnlyWorkoutMeasurements()
    {
        using var http = Fake(request =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal("/v4/users/me/dataTypes/exercise/dataPoints:reconcile", request.RequestUri!.AbsolutePath);
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            Assert.Equal("25", query["pageSize"]);
            Assert.Equal("exercise.interval.civil_start_time >= \"2026-03-07\" AND exercise.interval.civil_start_time < \"2026-03-10\"", query["filter"]);
            var fields = Assert.IsType<string>(query["fields"]);
            Assert.Contains("nextPageToken", fields);
            Assert.Contains("averagePaceSecondsPerMeter", fields);
            Assert.Contains("splitSummaries(", fields);
            Assert.Contains("splits(", fields);
            Assert.Contains("dataPointName,exercise(", fields);
            Assert.Contains("exerciseMetadata(hasGps)", fields);
            foreach (var excluded in new[] { "displayName", "notes", "location", "route", "poolLength", "dataSource" })
                Assert.DoesNotContain(excluded, fields, StringComparison.OrdinalIgnoreCase);

            if (query["pageToken"] == null)
                return """
                    {"dataPoints":[{"dataPointName":"users/987654321000/dataTypes/exercise/dataPoints/2026443605080188808","exercise":{
                      "exerciseMetadata":{"hasGps":true,"other":"private-metadata"},
                      "exerciseType":"TRAIL_RUN","notes":"private-note","displayName":"private-name",
                      "interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":7},"time":{"hours":23,"minutes":50}},
                        "startTime":"2026-03-08T07:50:00Z","endTime":"2026-03-08T08:30:00Z"},
                      "activeDuration":"1800.5s","metricsSummary":{"distanceMillimeters":5000250,"caloriesKcal":279.5,
                        "averageHeartRateBeatsPerMinute":"141","steps":"5350","averagePaceSecondsPerMeter":0.36,
                        "averageSpeedMillimetersPerSecond":2500,"elevationGainMillimeters":13500,
                        "heartRateZoneDurations":{"vigorousTime":"900s","moderateTime":"300s"},"activeZoneMinutes":"35",
                        "mobilityMetrics":{"avgCadenceStepsPerMinute":164,"avgStrideLengthMillimeters":"1150",
                          "avgGroundContactTimeDuration":"0.248s","avgVerticalOscillationMillimeters":"85"}},
                      "splitSummaries":[{"activeDuration":"301.2s","metricsSummary":{"distanceMillimeters":1000000,
                        "averagePaceSecondsPerMeter":0.301,"averageHeartRateBeatsPerMinute":"142"}}],
                      "splits":[{"activeDuration":"1s"}]
                    }}],"nextPageToken":"p+2&="}
                    """;
            Assert.Equal("p+2&=", query["pageToken"]);
            return """
                {"dataPoints":[
                  {"exercise":{"exerciseType":"TRAIL_RUN","interval":{"startTime":"2026-03-08T07:50:00Z",
                    "startUtcOffset":"-28800s","endTime":"2026-03-08T08:30:00Z"}}},
                  {"dataPointName":"users/me/dataTypes/exercise/dataPoints/2026443605080188808","exercise":{"exerciseType":"TRAIL_RUN",
                    "interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":7}}}}},
                  {"dataPointName":"users/me/dataTypes/exercise/dataPoints/../private","exercise":{"exerciseType":"WALKING","interval":{"startTime":"2026-03-08T02:00:00Z",
                    "startUtcOffset":"-28800s","endTime":"2026-03-08T02:15:00Z"},"metricsSummary":{"distanceMillimeters":500000}}},
                  {"exercise":{"exerciseType":"TREADMILL_WALK","activeDuration":"0s","metricsSummary":{"caloriesKcal":0},
                    "interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":8}}},
                    "splits":[{"startTime":"2026-03-08T12:00:00Z","endTime":"2026-03-08T12:02:01Z"}]}},
                  {"exercise":{"exerciseType":"RUNNING","interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":10}}}}}
                ]}
                """;
        });
        HealthDay[] days = [new(Start, Steps: 22), new(Start.AddDays(1)), new(Start.AddDays(2)) { WorkoutCount = 3 }];
        days = days.Select(await new GoogleHealthClient(http).ReadExerciseAsync("sample", Start, Start.AddDays(3), CancellationToken.None)).ToArray();

        var day = days[0];
        Assert.Equal(22, day.Steps);
        Assert.Equal(2, day.WorkoutCount);
        Assert.Equal(2700.5 / 60, day.WorkoutMinutes);
        Assert.Equal(5500.25, day.WorkoutDistanceMeters);
        Assert.Equal(279.5, day.WorkoutCalories);
        Assert.Equal(1800.5 / 60, day.RunningMinutes);
        Assert.Equal(5000.25, day.RunningDistanceMeters);
        var run = day.Workouts![0];
        Assert.Equal("2026443605080188808", run.Id);
        Assert.Equal(new DateTimeOffset(2026, 3, 8, 7, 50, 0, TimeSpan.Zero), run.StartTime);
        Assert.True(run.HasGps);
        Assert.Null(day.Workouts[1].Id);
        Assert.Null(day.Workouts[1].HasGps);
        Assert.DoesNotContain("987654321000", JsonSerializer.Serialize(days));
        Assert.Equal(23 * 60 + 50, run.StartMinute);
        Assert.Equal(2400, run.ElapsedSeconds);
        Assert.Equal(1800.5, run.ActiveSeconds);
        Assert.Equal(360, run.PaceSecondsPerKm);
        Assert.Equal(9, run.SpeedKph);
        Assert.Equal(13.5, run.ElevationGainMeters);
        Assert.Equal(164, run.Cadence);
        Assert.Equal(1.15, run.StrideMeters);
        Assert.Equal(900, run.VigorousSeconds);
        Assert.Equal(300, run.ModerateSeconds);
        Assert.Null(run.PeakSeconds);
        Assert.Equal(35, run.ActiveZoneMinutes);
        Assert.Equal(248, run.GroundContactMs);
        Assert.Equal(8.5, run.VerticalOscillationCm);
        Assert.Equal(new WorkoutSplit(301.2, null, 1000, 301, 142), Assert.Single(run.Splits!));
        Assert.Null(day.Workouts[1].ActiveSeconds);
        Assert.Equal(18 * 60, day.Workouts[1].StartMinute);
        Assert.Equal(0, days[1].WorkoutMinutes);
        Assert.Equal(0, days[1].WorkoutCalories);
        Assert.Null(days[1].WorkoutDistanceMeters);
        Assert.Null(days[1].RunningMinutes);
        Assert.Equal(121, Assert.Single(Assert.Single(days[1].Workouts!).Splits!).ElapsedSeconds);
        Assert.Equal(new HealthDay(Start.AddDays(2)), days[2]);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(days));
    }

    [Theory]
    [InlineData("""{"exerciseType":"RUNNING","interval":{"startTime":"2026-03-07T12:00:00Z"}}""")]
    [InlineData("""{"exerciseType":"RUNNING","interval":{"startTime":"2026-03-07T12:00:00Z","startUtcOffset":"0s"},"activeDuration":"-1s"}""")]
    [InlineData("""{"exerciseType":"RUNNING","interval":{"startTime":"2026-03-07T12:00:00Z","startUtcOffset":"0s"},"metricsSummary":{"distanceMillimeters":-10}}""")]
    public async Task InvalidLaterPageCannotReplaceCachedExercise(string invalid)
    {
        var cached = new HealthDay(Start) { WorkoutMinutes = 30 };
        using var http = Fake(request => !request.RequestUri!.AbsolutePath.Contains("/exercise/") ? "{}" : request.RequestUri.Query.Contains("pageToken=")
            ? """{"dataPoints":[{"exercise":""" + invalid + "}]}"
            : """
              {"dataPoints":[{"exercise":{"exerciseType":"RUNNING","activeDuration":"60s",
                "interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":7}}}}}],"nextPageToken":"more"}
              """);
        var read = await new GoogleHealthClient(http).ReadAsync("sample", new HashSet<string> { GoogleScopes.Activity },
            Start, Start, CancellationToken.None, [cached]);
        Assert.Equal("exercise", Assert.Single(read.Denied).Operation);
        Assert.Equal(cached.WorkoutMinutes, Assert.Single(read.Days).WorkoutMinutes);
    }

    [Fact]
    public async Task RouteKeepsTrackBreaksAndSkipsInvalidPositionsAndSinglePoints()
    {
        static string Point(string lat) => $"<Trackpoint><Position><LatitudeDegrees>{lat}</LatitudeDegrees>" +
            "<LongitudeDegrees>0</LongitudeDegrees></Position></Trackpoint>";
        using var http = Fake(_ => $"""
            <TrainingCenterDatabase xmlns="http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2">
              <Activities><Activity><Lap>
                <Track>{Point("0")}{Point("1")}{Point("1")}{Point("NaN")}{Point("2")}{Point("3")}</Track>
                <Track>{Point("4")}{Point("5")}<Trackpoint/>{Point("6")}{Point("92")}{Point("7")}</Track>
              </Lap></Activity></Activities>
            </TrainingCenterDatabase>
            """);
        var route = await WorkoutRoute.ReadAsync(http, "sample", "42", CancellationToken.None);
        Assert.Equal(3, route.Segments.Length);
        Assert.All(route.Segments, segment => Assert.Equal(2, segment.Length));
        Assert.Equal([0d, 1, 2, 3, 4, 5], route.Segments.SelectMany(segment => segment.Select(p => p[0])));
    }

    [Fact]
    public async Task RouteBoundsLongTracksWithoutDroppingTheFinishAndDisallowsDocumentTypes()
    {
        var track = string.Concat(Enumerable.Range(0, 5000).Select(n =>
            $"<Trackpoint><Position><LatitudeDegrees>12.0{n:D4}</LatitudeDegrees><LongitudeDegrees>6</LongitudeDegrees></Position></Trackpoint>"));
        using var http = Fake(_ => $"<TrainingCenterDatabase><Track>{track}</Track></TrainingCenterDatabase>");
        var segment = Assert.Single((await WorkoutRoute.ReadAsync(http, "sample", "42", CancellationToken.None)).Segments);
        Assert.InRange(segment.Length, 2, 4096);
        Assert.Equal(12d, segment[0][0]);
        Assert.Equal(12.04999, segment[^1][0]);
        using var invalid = Fake(_ => "<!DOCTYPE TrainingCenterDatabase><TrainingCenterDatabase/>");
        await Assert.ThrowsAsync<System.Xml.XmlException>(() => WorkoutRoute.ReadAsync(invalid, "sample", "42", CancellationToken.None));
    }

    private static HttpClient Fake(Func<HttpRequestMessage, string> respond) =>
        new(new Handler(respond)) { BaseAddress = new Uri("https://health.googleapis.com/v4/") };

    private sealed class Handler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(respond(request), Encoding.UTF8, "application/json")
            });
    }
}
