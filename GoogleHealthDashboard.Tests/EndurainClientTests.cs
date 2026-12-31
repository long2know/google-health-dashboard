using System.Net;
using System.Text.Json;

namespace GoogleHealthDashboard.Tests;

public sealed class EndurainClientTests
{
    private const string Id = "e2b8db71-4e76-44d5-8a42-030169b4e519";
    private const string OtherId = "7e951022-dd45-4350-b242-231e34371f57";
    private const string Strava = "https://www.strava.com/activities/9007199254740993";
    private const string Streams = "/" + Id + "/streams?max_points=2400";
    private static readonly EndurainConnection Connection = new("https://fitness.example.org/apps/endurance", "test-only-key");
    private static readonly DateOnly Date = new(2026, 3, 7);
    private static readonly WorkoutSummary Run = new("RUNNING", 1430, 1800, 1900, 5000,
        null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null)
    {
        StartTime = new DateTimeOffset(2026, 3, 8, 7, 50, 0, TimeSpan.Zero)
    };

    [Fact]
    public async Task VerifiesOneOwnerRecordWithPerRequestKeyAndRequiresHttps()
    {
        using var http = Fake(path =>
        {
            Assert.Equal("?num_records=1&page_number=1", path);
            return Json("""{"items":[],"total":0,"page":1,"num_records":1,"next":null}""");
        });
        var client = new EndurainClient(http);
        await client.VerifyAsync(Connection, default);
        Assert.Empty(http.DefaultRequestHeaders);
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.VerifyAsync(Connection with { BaseUrl = "http://localhost" }, default));
    }

    [Fact]
    public async Task ReadsOnlyTheUniqueOwnerMatchAcrossMidnightAndAlignsSparseChannelsByIndex()
    {
        using var http = Fake(path =>
        {
            const string range = "&start_date=2026-03-06&end_date=2026-03-08";
            return path switch
            {
                "?num_records=50&page_number=1" + range => Json($$"""
                    {"items":[{"id":"{{OtherId}}","activity_type":"ride","distance":5000,"start_time":"2026-03-08T07:50:00Z"}],
                     "page":1,"num_records":1,"total":2,"next":2}
                    """),
                "?num_records=50&page_number=2" + range => Json($$"""
                    {"items":[{"id":"{{Id}}","activity_type":"trail_run","start_time":"2026-03-07T23:50:15-08:00",
                      "distance":5040,"total_elapsed_time":1902,"strava_activity_id":9007199254740993,
                      "name":"Sunset run","city":" ","town":"Bath","country":"UK","average_hr":134,"max_hr":179,
                      "elevation_gain":31,"elevation_loss":12,"average_speed":2.7,"max_speed":4.1,
                      "average_cad":161,"max_cad":175,"average_power":202,"max_power":259,
                      "user_id":"private-owner","description":"private-description","private_notes":"private-notes"}],
                     "page":2,"num_records":1,"total":2,"next":null}
                    """),
                Streams => Json("""
                    {"offsets_ms":[-1,0,1250,1250,1000,2700],"heart_rate":[0,121,null,155,130,999],
                     "distance":[0,0,3.5,4,5,7],"elevation":[0,-10],"speed":[1,2.7,-1],"cadence":[0,163],
                     "power":[0,200],"temperature":[0,-2],"latitude":[0,38,91],"longitude":[0,-9,-8],
                     "heart_rate_zones":{"zone_1":{"hr":"0 - 100","time_seconds":0},"zone_2":{"hr":"101 - 132","time_seconds":27},
                         "zone_3":{"hr":"private-text","time_seconds":12},"zone_4":{"time_seconds":-10}},
                     "raw":"private-stream"}
                    """),
                _ => throw new InvalidOperationException(path)
            };
        });
        var activity = Assert.IsType<EndurainActivity>(await new EndurainClient(http).FindAsync(Connection, Run, Date, null, default));
        Assert.Equal(new WorkoutLinks(Strava, $"{Connection.BaseUrl}/activity/{Id}"), activity.Links);
        Assert.Equal("Sunset run", activity.Name);
        Assert.Equal("Bath, UK", activity.Location);
        Assert.Equal([new EndurainZone(1, "0 - 100", 0), new EndurainZone(2, "101 - 132", 27), new EndurainZone(3, null, 12)], activity.Zones);
        Assert.Equal((134d, 179d, 31d, 12d),
            (activity.AverageBpm, activity.MaxBpm, activity.ElevationGainMeters, activity.ElevationLossMeters));
        Assert.Equal((2.7, 4.1, 161d, 175d, 202d, 259d), (activity.AverageSpeedMps, activity.MaxSpeedMps,
            activity.AverageCadence, activity.MaxCadence, activity.AveragePowerWatts, activity.MaxPowerWatts));
        Assert.Equal([new WorkoutSample(0, 0, -10, 121, 2.7, 163, 200, -2, 38, -9),
            new WorkoutSample(1.25, 3.5), new WorkoutSample(2.7, 7)], activity.Samples);
        var result = JsonSerializer.Serialize(activity);
        Assert.DoesNotContain("private", result);
        Assert.DoesNotContain(Connection.ApiKey, result);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExactLinksIdentifyAnOwnerRowWithoutGuessingFromTimeOrFollowingTheLink(bool byId)
    {
        var links = byId ? new WorkoutLinks(null, $"{Connection.BaseUrl}/activity/{Id.ToUpperInvariant()}")
            : new WorkoutLinks(Strava, null);
        using var http = Fake(path => path == Streams ? Json("""{"offsets_ms":[]}""") : Json($$"""
            {"items":[{"id":"{{OtherId}}","strava_activity_id":9007199254740992},
                      {"id":"{{Id}}","strava_activity_id":"9007199254740993","name":"{{Connection.ApiKey}}"}]}
            """));
        var activity = await new EndurainClient(http).FindAsync(Connection, Run with { StartTime = null }, Date, links, default);
        Assert.NotNull(activity);
        Assert.Equal(new WorkoutLinks(Strava, $"{Connection.BaseUrl}/activity/{Id}"), activity.Links);
        Assert.Null(activity.Name);
        Assert.Empty(activity.Samples);
    }

    [Theory]
    [InlineData("MOUNTAIN_BIKE", "mtb_ride")]
    [InlineData("STATIONARY_BIKE", "indoor_ride")]
    [InlineData("SWIMMING_POOL", "lap_swimming")]
    [InlineData("TRAIL_RUN", "run")]
    public async Task VerifiesMissingStravaIdFromOneOwnerDetailAndKeepsLinksWhenStreamsAreUnavailable(string google, string sport)
    {
        using var http = Fake(path => path switch
        {
            ['?', ..] => Json($$"""
                {"items":[{"id":"{{Id}}","activity_type":"{{sport}}","start_time":"2026-03-08T07:50:00Z",
                           "total_timer_time":1800,"strava_activity_id":null}]}
                """),
            "/" + Id => Json($$"""
                {"id":"{{Id}}","sources":[{"kind":"garmin","external_id":"12"},{"kind":"strava","external_id":"../untrusted"},
                    {"kind":"strava","external_id":"9007199254740993"}],"private_notes":"private"}
                """),
            Streams => new(HttpStatusCode.NotFound),
            _ => throw new InvalidOperationException(path)
        });
        var activity = await new EndurainClient(http).FindAsync(Connection, Run with { Type = google }, Date, new(Strava, null), default);
        Assert.NotNull(activity);
        Assert.Equal(new WorkoutLinks(Strava, $"{Connection.BaseUrl}/activity/{Id}"), activity.Links);
        Assert.Empty(activity.Samples);
    }

    [Fact]
    public async Task DoesNotGuessAmongMultipleStravaSourcesOrAcceptAnUnboundedTimeline()
    {
        using var http = Fake(path => path switch
        {
            ['?', ..] => Json($$"""
                {"items":[{"id":"{{Id}}","sources":[{"kind":"strava","external_id":"123"},{"kind":"strava","external_id":"456"}]}]}
                """),
            Streams => Json(JsonSerializer.Serialize(new { offsets_ms = Enumerable.Range(0, 2500), heart_rate = Enumerable.Repeat(140, 2500) })),
            _ => throw new InvalidOperationException(path)
        });
        var activity = await new EndurainClient(http).FindAsync(Connection, Run, Date, new(null, $"{Connection.BaseUrl}/activity/{Id}"), default);
        Assert.NotNull(activity);
        Assert.Null(activity.Links.Strava);
        Assert.Equal(2400, activity.Samples.Length);
    }

    [Theory]
    [InlineData("ride", "2026-03-08T07:50:00Z", 1900, 5000)]
    [InlineData("run", "2026-03-08T07:50:00", 1900, 5000)]
    [InlineData("run", "2026-03-08T08:00:00Z", 1900, 5000)]
    [InlineData("run", "2026-03-08T07:50:00Z", null, null)]
    [InlineData("run", "2026-03-08T07:50:00Z", 1200, 5000)]
    [InlineData("run", "2026-03-08T07:50:00Z", 1900, 8000)]
    public async Task RequiresCompatibleSportInstantAndNonConflictingMeasurements(string type, string start, int? elapsed, int? distance)
    {
        var row = new { id = Id, activity_type = type, start_time = start, total_elapsed_time = elapsed, distance };
        using var http = Fake(path =>
        {
            Assert.StartsWith("?", path);
            return Json(JsonSerializer.Serialize(new { items = new[] { row } }));
        });
        Assert.Null(await new EndurainClient(http).FindAsync(Connection, Run, Date, null, default));
    }

    [Fact]
    public async Task NeverUsesLocalMinuteOrForeignAndMissingLinksAsHints()
    {
        using var http = Fake(path =>
        {
            Assert.StartsWith("?", path);
            return Json($$"""
                {"items":[{"id":"{{Id}}","activity_type":"run","start_time":"2026-03-08T07:50:00Z","distance":5000,"strava_activity_id":123}]}
                """);
        });
        var client = new EndurainClient(http);
        Assert.Null(await client.FindAsync(Connection, Run with { StartTime = null }, Date, null, default));
        Assert.Null(await client.FindAsync(Connection, Run, Date, new(null, $"https://elsewhere.example/activity/{Id}"), default));
        Assert.Null(await client.FindAsync(Connection, Run, Date, new(Strava, null), default));
    }

    [Theory]
    [InlineData(2, 2)]
    [InlineData(1, 2)]
    [InlineData(null, 2)]
    [InlineData(2, 999999)]
    public async Task AmbiguousIncompleteOrExcessivePagesNeverFetchStreams(int? next, int total)
    {
        var calls = 0;
        using var http = Fake(path =>
        {
            Assert.StartsWith("?", path);
            Assert.True(++calls <= 2);
            var row = new { id = calls == 1 ? Id : OtherId, activity_type = "run", start_time = Run.StartTime, total_timer_time = 1800 };
            return Json(JsonSerializer.Serialize(new { items = new[] { row }, total, next = calls == 1 ? next : null }));
        });
        Assert.Null(await new EndurainClient(http).FindAsync(Connection, Run, Date, null, default));
    }

    [Fact]
    public async Task RejectsOversizedOrMalformedListsAndOnlyExposesHttpStatusOnFailure()
    {
        using var oversized = Fake(_ => Json(new string(' ', 1024 * 1024 + 1)));
        await Assert.ThrowsAsync<HttpRequestException>(() => new EndurainClient(oversized).VerifyAsync(Connection, default));
        using var malformed = Fake(_ => Json("{}"));
        await Assert.ThrowsAsync<InvalidDataException>(() => new EndurainClient(malformed).VerifyAsync(Connection, default));
        using var failed = Fake(_ => new(HttpStatusCode.Unauthorized)
        {
            ReasonPhrase = Connection.ApiKey, Content = new StringContent(Connection.ApiKey)
        });
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => new EndurainClient(failed).VerifyAsync(Connection, default));
        Assert.Equal(HttpStatusCode.Unauthorized, error.StatusCode);
        Assert.DoesNotContain(Connection.ApiKey, error.ToString());
    }

    private static HttpResponseMessage Json(string json) => new(HttpStatusCode.OK) { Content = new StringContent(json) };
    private static HttpClient Fake(Func<string, HttpResponseMessage> send) => new(new Handler(send));

    private sealed class Handler(Func<string, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal(Connection.ApiKey, Assert.Single(request.Headers.GetValues("X-API-Key")));
            Assert.Null(request.Headers.Authorization);
            var root = Connection.BaseUrl + "/api/v1/activities";
            var url = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith(root, url);
            Assert.DoesNotContain(Connection.ApiKey, url);
            return Task.FromResult(send(url[root.Length..]));
        }
    }
}
