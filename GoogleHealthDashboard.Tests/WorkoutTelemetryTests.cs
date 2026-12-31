using System.Net;
using System.Text.Json;

namespace GoogleHealthDashboard.Tests;

public sealed class WorkoutTelemetryTests
{
    private static readonly WorkoutSummary Run = new(
        "RUNNING", 119, 60, 120.5, null, null, 131, null, null, null, null, null, null, null,
        null, null, null, null, null, null, null, null, null)
    {
        Id = "42", HasGps = true, StartTime = new(2026, 3, 8, 1, 59, 0, TimeSpan.FromHours(-8))
    };

    private const string Track = """
        <TrainingCenterDatabase xmlns="http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2"
            xmlns:x="http://www.garmin.com/xmlschemas/ActivityExtension/v2">
          <Activities><Activity><Notes>private</Notes><Lap><Track>
            <Trackpoint><Time>2026-03-08T09:59:00Z</Time>
              <Position><LatitudeDegrees>0</LatitudeDegrees><LongitudeDegrees>-1</LongitudeDegrees></Position>
              <AltitudeMeters>-2.5</AltitudeMeters><DistanceMeters>0</DistanceMeters><Cadence>154</Cadence>
            </Trackpoint>
            <Trackpoint><Time>2026-03-08T09:59:05Z</Time>
              <Position><LatitudeDegrees>0</LatitudeDegrees><LongitudeDegrees>-1</LongitudeDegrees></Position>
              <DistanceMeters>15</DistanceMeters><HeartRateBpm><Value>152</Value></HeartRateBpm>
            </Trackpoint>
            <Trackpoint><Time>2026-03-08T09:59:10.5Z</Time>
              <Position><LatitudeDegrees>0.001</LatitudeDegrees><LongitudeDegrees>-1</LongitudeDegrees></Position>
              <DistanceMeters>32</DistanceMeters><AltitudeMeters>0</AltitudeMeters>
              <Extensions><x:TPX><x:Speed>3.55</x:Speed><x:RunCadence>165</x:RunCadence></x:TPX></Extensions>
            </Trackpoint>
          </Track></Lap></Activity></Activities>
        </TrainingCenterDatabase>
        """;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneExportKeepsRecordedMeasurementsButOnlyGrantedPulse(bool metrics)
    {
        using var http = Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal("?alt=media&partialData=true", request.RequestUri!.Query);
            return Reply(Track);
        });
        var result = await new GoogleHealthClient(http).ReadTelemetryAsync("sample", Run with { HasGps = null },
            true, metrics, CancellationToken.None);

        double? bpm = metrics ? 152 : null;
        Assert.Equal(bpm, result.MaxBpm);
        Assert.Equal([
            new WorkoutSample(0, 0, -2.5, Cadence: 154, Latitude: 0, Longitude: -1),
            new WorkoutSample(5, 15, Bpm: bpm, SpeedMps: 3, Latitude: 0, Longitude: -1),
            new WorkoutSample(10.5, 32, 0, SpeedMps: 3.55, Cadence: 165, Latitude: .001, Longitude: -1)
        ], result.Samples);
        Assert.Equal(2, Assert.Single(result.Segments).Length);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(result));
        Assert.Null(http.DefaultRequestHeaders.Authorization);
    }

    [Fact]
    public async Task RouteStillReturnsOnlyCoordinates()
    {
        using var http = Fake((request, _) =>
        {
            Assert.Equal("?alt=media", request.RequestUri!.Query);
            return Reply(Track);
        });
        var route = await WorkoutRoute.ReadAsync(http, "sample", "42", CancellationToken.None);
        Assert.Equal("""{"Segments":[[[0,-1],[0.001,-1]]]}""", JsonSerializer.Serialize(route));
    }

    [Fact]
    public async Task NeverDerivesSpeedAcrossTrackBreaksDropsCounterResetsOrImplausibleJumps()
    {
        using var http = Fake((_, _) => Reply("""
            <TrainingCenterDatabase><Track>
              <Trackpoint><Time>2026-03-08T09:59:00Z</Time><DistanceMeters>0</DistanceMeters></Trackpoint>
              <Trackpoint><Time>bad</Time><DistanceMeters>6</DistanceMeters></Trackpoint>
              <Trackpoint><Time>2026-03-08T09:59:04Z</Time><DistanceMeters>12</DistanceMeters></Trackpoint>
              <Trackpoint><Time>2026-03-08T09:59:05Z</Time><DistanceMeters>7012</DistanceMeters></Trackpoint>
              <Trackpoint><Time>2026-03-08T09:59:06Z</Time><DistanceMeters>2</DistanceMeters></Trackpoint>
            </Track><Track>
              <Trackpoint><Time>2026-03-08T09:59:07Z</Time><DistanceMeters>5</DistanceMeters></Trackpoint>
              <Trackpoint><Time>2026-03-08T10:00:30Z</Time><DistanceMeters>90</DistanceMeters></Trackpoint>
              <Trackpoint><Time>2026-03-08T10:00:31Z</Time><AltitudeMeters>-1</AltitudeMeters>
                <DistanceMeters>NaN</DistanceMeters><Speed>Infinity</Speed><Cadence>-1</Cadence>
                <Position><LatitudeDegrees>100</LatitudeDegrees><LongitudeDegrees>1</LongitudeDegrees></Position>
              </Trackpoint>
              <Trackpoint><Time>2026-03-08T10:00:32Z</Time><DistanceMeters>96</DistanceMeters></Trackpoint>
              <Trackpoint><Time>2026-03-08T10:01:01Z</Time><DistanceMeters>120</DistanceMeters></Trackpoint>
            </Track></TrainingCenterDatabase>
            """));
        var result = await new GoogleHealthClient(http).ReadTelemetryAsync("sample", Run, true, false, CancellationToken.None);
        Assert.Equal([0d, 4, 5, 6, 7, 90, 91, 92], result.Samples.Select(p => p.Seconds));
        Assert.All(result.Samples, p => Assert.Null(p.SpeedMps));
        Assert.Equal(new WorkoutSample(91, ElevationMeters: -1), result.Samples[^2]);
        Assert.Empty(result.Segments);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task MetricsWithoutAnExportUsePhysicalWorkoutBoundariesAndPagedPulse(bool location, bool gps)
    {
        using var http = Fake((request, body) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            var range = body.GetProperty("range");
            Assert.Equal("2026-03-08T09:59:00Z", range.GetProperty("startTime").GetString());
            Assert.Equal("2026-03-08T10:01:00.5Z", range.GetProperty("endTime").GetString());
            if (!body.TryGetProperty("pageToken", out var token))
                return Reply("""
                    {"rollupDataPoints":[
                      {"startTime":"2026-03-08T10:00:00Z","heartRate":{"beatsPerMinuteAvg":132.5,"beatsPerMinuteMax":"153"}},
                      {"startTime":"2026-03-08T09:58:59Z","heartRate":{"beatsPerMinuteAvg":200,"beatsPerMinuteMax":222}},
                      {"startTime":"2026-03-08T10:01:00.5Z","heartRate":{"beatsPerMinuteAvg":200,"beatsPerMinuteMax":222}},
                      {"startTime":"2026-03-08T10:01:00Z","endTime":"2026-03-08T10:02:00Z","heartRate":{"beatsPerMinuteMax":220}},
                      {"startTime":"2026-03-08T09:59:05Z","heartRate":{"beatsPerMinuteAvg":0}},
                      {"startTime":"2026-03-08T09:59:10Z"}
                    ],"nextPageToken":"next+"}
                    """);
            Assert.Equal("next+", token.GetString());
            return Reply("""
                {"rollupDataPoints":[
                  {"startTime":"2026-03-08T09:59:00Z","heartRate":{"beatsPerMinuteAvg":"121","beatsPerMinuteMax":130}},
                  {"startTime":"2026-03-08T10:01:00Z","endTime":"2026-03-08T10:01:00.5Z","heartRate":{"beatsPerMinuteMax":155}}
                ]}
                """);
        });
        var result = await new GoogleHealthClient(http).ReadTelemetryAsync("sample", Run with { HasGps = gps },
            location, true, CancellationToken.None);
        Assert.Equal([new WorkoutSample(0, Bpm: 121), new WorkoutSample(60, Bpm: 132.5)], result.Samples);
        Assert.Equal(155, result.MaxBpm);
        Assert.Empty(result.Segments);
    }

    [Fact]
    public async Task MissingGrantOrExactIntervalNeverIssuesAnUnboundedRequest()
    {
        using var http = Fake((_, _) => throw new InvalidOperationException());
        var client = new GoogleHealthClient(http);
        Assert.Empty((await client.ReadTelemetryAsync("sample", Run, false, false, CancellationToken.None)).Samples);
        Assert.Empty((await client.ReadTelemetryAsync("sample", Run with { Id = "../42" }, true, false, CancellationToken.None)).Samples);
        foreach (var workout in new[] { Run with { StartTime = null }, Run with { ElapsedSeconds = null }, Run with { ElapsedSeconds = 0 } })
            Assert.Empty((await client.ReadTelemetryAsync("sample", workout, false, true, CancellationToken.None)).Samples);
    }

    [Theory]
    [InlineData(HttpStatusCode.OK, HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.OK, HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.Forbidden, HttpStatusCode.OK)]
    public async Task MissingTcxPulseMergesIndependentReadingsWithoutLosingEitherStream(HttpStatusCode export, HttpStatusCode pulse)
    {
        using var http = Fake((request, _) => request.Method == HttpMethod.Get
            ? Reply(Track.Replace("<Value>152</Value>", "<Value>0</Value>"), export)
            : Reply("""
                {"rollupDataPoints":[
                  {"startTime":"2026-03-08T09:59:00Z","heartRate":{"beatsPerMinuteAvg":123,"beatsPerMinuteMax":147}},
                  {"startTime":"2026-03-08T09:59:15Z","heartRate":{"beatsPerMinuteAvg":130,"beatsPerMinuteMax":138}}
                ]}
                """, pulse));
        var result = await new GoogleHealthClient(http).ReadTelemetryAsync("sample", Run, true, true, CancellationToken.None);
        Assert.Equal(export == HttpStatusCode.OK ? 1 : 0, result.Segments.Length);
        Assert.Equal(export == HttpStatusCode.OK ? -2.5 : (double?)null, result.Samples[0].ElevationMeters);
        Assert.Equal(pulse == HttpStatusCode.OK ? 123 : (double?)null, result.Samples[0].Bpm);
        Assert.Equal(pulse == HttpStatusCode.OK ? 147 : (double?)null, result.MaxBpm);
        Assert.Equal(export != HttpStatusCode.OK ? 2 : pulse != HttpStatusCode.OK ? 3 : 4, result.Samples.Length);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task EitherUnauthorizedReadRequiresTokenRefresh(bool export)
    {
        using var http = Fake((request, _) => !export && request.Method == HttpMethod.Get
            ? Reply("<TrainingCenterDatabase/>") : new HttpResponseMessage(HttpStatusCode.Unauthorized));
        var error = await Assert.ThrowsAnyAsync<HttpRequestException>(() =>
            new GoogleHealthClient(http).ReadTelemetryAsync("sample", Run, true, true, CancellationToken.None));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
    }

    [Fact]
    public async Task MalformedExportDoesNotPublishItsPartialTrackOrPreventPulseFallback()
    {
        using var http = Fake((request, _) => request.Method == HttpMethod.Get
            ? Reply(Track.Replace("</TrainingCenterDatabase>", ""))
            : Reply("""
                {"rollupDataPoints":[
                  {"startTime":"2026-03-08T09:59:05Z","heartRate":{"beatsPerMinuteAvg":125,"beatsPerMinuteMax":135}}
                ]}
                """));
        var result = await new GoogleHealthClient(http).ReadTelemetryAsync("sample", Run, true, true, CancellationToken.None);
        Assert.Empty(result.Segments);
        Assert.Equal(new WorkoutSample(5, Bpm: 125), Assert.Single(result.Samples));
        Assert.Equal(135, result.MaxBpm);
    }

    [Fact]
    public async Task CancellationStopsFallback()
    {
        using var stop = new CancellationTokenSource();
        using var http = Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            stop.Cancel();
            return Reply("<TrainingCenterDatabase/>");
        });
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            new GoogleHealthClient(http).ReadTelemetryAsync("sample", Run, true, true, stop.Token));
    }

    [Fact]
    public async Task LongTracksKeepTheFinishAndPeakEvenWithoutSummaryStartTime()
    {
        var track = string.Concat(Enumerable.Range(0, 8192).Select(i =>
            $"<Trackpoint><Time>{Run.StartTime!.Value.AddSeconds(i):O}</Time><DistanceMeters>{i}</DistanceMeters>" +
            $"<Position><LatitudeDegrees>0.{i:D4}</LatitudeDegrees><LongitudeDegrees>0</LongitudeDegrees></Position>" +
            $"<HeartRateBpm><Value>{(i == 8190 ? 171 : 140)}</Value></HeartRateBpm></Trackpoint>"));
        using var http = Fake((_, _) => Reply($"<TrainingCenterDatabase><Track>{track}</Track></TrainingCenterDatabase>"));
        var result = await new GoogleHealthClient(http).ReadTelemetryAsync("sample",
            Run with { StartTime = null, ElapsedSeconds = 8192 }, true, true, CancellationToken.None);
        Assert.InRange(result.Samples.Length, 2, 4096);
        Assert.Equal(0, result.Samples[0].Seconds);
        Assert.Equal(8191, result.Samples[^1].Seconds);
        var segment = Assert.Single(result.Segments);
        Assert.InRange(segment.Length, 2, 4096);
        Assert.Equal(.8191, segment[^1][0]);
        Assert.Equal(171, result.MaxBpm);
    }

    private static HttpResponseMessage Reply(string text, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(text) };

    private static HttpClient Fake(Func<HttpRequestMessage, JsonElement, HttpResponseMessage> reply) =>
        new(new Handler(reply)) { BaseAddress = new Uri("https://health.googleapis.com/v4/") };

    private sealed class Handler(Func<HttpRequestMessage, JsonElement, HttpResponseMessage> reply) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("Bearer sample", request.Headers.Authorization?.ToString());
            if (request.Method == HttpMethod.Get)
                Assert.Equal("/v4/users/me/dataTypes/exercise/dataPoints/42:exportExerciseTcx", request.RequestUri!.AbsolutePath);
            else
                Assert.Equal("/v4/users/me/dataTypes/heart-rate/dataPoints:rollUp", request.RequestUri!.PathAndQuery);
            using var body = request.Content == null ? null : JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct));
            return reply(request, body?.RootElement ?? default);
        }
    }
}
