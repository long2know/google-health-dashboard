using System.Net;
using System.Text.Json;

namespace HealthDashboard.Tests;

public sealed class EndurainClientTests
{
    private const string Id = "e2b8db71-4e76-44d5-8a42-030169b4e519";
    private const string OtherId = "7e951022-dd45-4350-b242-231e34371f57";
    private const string ThirdId = "25fc67c4-dc31-4ed5-9318-717241366d13";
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
    public async Task ReadsOneChangePageInOrderIncludingDeletionsAndMultisportLegsAndRenewsTheCursor()
    {
        const string query = "?types=activity&num_records=100";
        var calls = 0;
        using var http = Fake(path =>
        {
            calls++;
            return path switch
            {
                query => Json($$$"""
                    {"changes":[
                      {"type":"activity","id":"{{{Id}}}","record":null},
                      {"type":"activity","id":"{{{Id}}}","record":{"id":"{{{Id}}}","activity_type":"run",
                       "start_time":"2026-03-08T07:50:00Z","total_timer_time":1800,"name":"Evening run",
                       "private_notes":"private-notes","city":"private-place","map_thumbnail_url":"private-map",
                       "sources":[{"kind":"strava","external_id":"9007199254740993"}]}},
                      {"type":"activity","id":"{{{OtherId}}}","record":{"id":"{{{OtherId}}}","activity_type":"ride",
                       "start_time":"2026-03-08T11:00:00Z"}},
                      {"type":"activity","id":"{{{OtherId}}}","record":null},
                      {"type":"activity","id":"{{{ThirdId}}}","record":{"id":"{{{ThirdId}}}","parent_activity_id":"{{{Id}}}"}}],
                     "next_cursor":"next+/=&","has_more":true}
                    """),
                query + "&cursor=next%2B%2F%3D%26" => Json("""{"changes":[],"next_cursor":"renewed","has_more":false}"""),
                _ => throw new InvalidOperationException(path)
            };
        }, "sync");
        var api = new EndurainClient(http);
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles");
        var page = await api.ReadChangesAsync(Connection, null, zone, default);
        Assert.Equal(1, calls);
        Assert.True(page.HasMore);
        Assert.Equal("next+/=&", page.Cursor);
        Assert.Equal(3, page.Changes.Count);
        var run = Assert.IsType<EndurainSession>(page.Changes[Guid.Parse(Id)]);
        Assert.Equal(Date, run.Date);
        Assert.Equal(Strava, run.Strava);
        Assert.True(EndurainClient.Matches(run, Run));
        Assert.Null(page.Changes[Guid.Parse(OtherId)]);
        Assert.Null(page.Changes[Guid.Parse(ThirdId)]);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(page));
        var last = await api.ReadChangesAsync(Connection, page.Cursor, zone, default);
        Assert.False(last.HasMore);
        Assert.Empty(last.Changes);
        Assert.Equal("renewed", last.Cursor);
    }

    [Theory]
    [InlineData("""{"changes":[],"has_more":false}""")]
    [InlineData("""{"changes":[],"next_cursor":"next"}""")]
    [InlineData("""{"changes":[],"next_cursor":"","has_more":false}""")]
    [InlineData("""{"changes":[],"next_cursor":"next","has_more":true}""")]
    [InlineData("""{"changes":[null],"next_cursor":"next","has_more":false}""")]
    [InlineData($$"""{"changes":[{"id":"{{Id}}","type":"activity"}],"next_cursor":"next","has_more":false}""")]
    [InlineData($$"""{"changes":[{"id":"{{Id}}","type":"gear","record":null}],"next_cursor":"next","has_more":false}""")]
    [InlineData($$"""{"changes":[{"id":"{{Id}}","type":"activity","record":null}],"next_cursor":"old","has_more":true}""")]
    [InlineData($$$"""{"changes":[{"id":"{{{Id}}}","type":"activity","record":{"id":"{{{OtherId}}}","parent_activity_id":"{{{Id}}}"}}],"next_cursor":"next","has_more":false}""")]
    public async Task RejectsMalformedChangeEnvelopesAndNeverTreatsMissingFieldsAsDeletions(string json)
    {
        using var http = Fake(_ => Json(json), "sync");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new EndurainClient(http).ReadChangesAsync(Connection, "old", TimeZoneInfo.Utc, default));
    }

    [Fact]
    public async Task BoundsRawChangeCountEvenWhenChangesReferToTheSameActivity()
    {
        var changes = Enumerable.Repeat(new { type = "activity", id = Id, record = (object?)null }, 101);
        using var http = Fake(_ => Json(JsonSerializer.Serialize(new { changes, next_cursor = "new", has_more = false })), "sync");
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new EndurainClient(http).ReadChangesAsync(Connection, null, TimeZoneInfo.Utc, default));
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Gone)]
    [InlineData(HttpStatusCode.PartialContent)]
    public async Task PreservesSyncHttpStatusWithoutReturningProviderText(HttpStatusCode status)
    {
        using var http = Fake(_ => new(status) { ReasonPhrase = "private", Content = new StringContent("private") }, "sync");
        var error = await Assert.ThrowsAsync<HttpRequestException>(() =>
            new EndurainClient(http).ReadChangesAsync(Connection, "old", TimeZoneInfo.Utc, default));
        Assert.Equal(status, error.StatusCode);
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public async Task HistoryUsesActivityThenAccountZoneAndCachesOnlyInRangeSummaryFields()
    {
        const string range = "&start_date=2026-03-06&end_date=2026-03-09";
        using var http = Fake(path => path switch
        {
            "?num_records=200&page_number=1" + range => Json($$"""
                {"total":3,"page":1,"num_records":2,"next":2,"items":[
                  {"id":"{{OtherId}}","activity_type":"mtb_ride","start_time":"2026-03-09T10:00:00Z"},
                  {"id":"{{Id}}","activity_type":"trail_run","start_time":"2026-03-08T07:50:00Z",
                   "timezone":"America/Los_Angeles","distance":5000,"total_elapsed_time":1900,"total_timer_time":1800,
                   "average_speed":2.5,"average_cad":165,"average_hr":143,"max_hr":172,"pace":0.36,"calories":301,"elevation_gain":120,
                   "name":"  Evening run  ","strava_activity_id":9007199254740993,"user_id":"private-owner",
                   "city":"private-city","description":"private-details","private_notes":"private-notes",
                   "map_thumbnail_url":"private-map","streams":{"heart_rate":"private-stream"} }]}
                """),
            "?num_records=200&page_number=2" + range => Json($$"""
                {"total":3,"page":2,"num_records":2,"next":null,"items":[
                  {"id":"{{ThirdId}}","activity_type":"indoor_ride","timezone":null,
                   "start_time":"2026-03-09T03:30:00+00:00","end_time":"2026-03-09T04:10:00Z",
                   "name":"ride {{Connection.ApiKey}}","strava_activity_id":"../untrusted","average_hr":-10,"max_hr":275}]}
                """),
            _ => throw new InvalidOperationException(path)
        });
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var rows = await new EndurainClient(http).ReadHistoryAsync(Connection, Date, Date.AddDays(1), zone, default);
        Assert.Equal(2, rows.Count);
        var run = rows[0];
        Assert.Equal((Guid.Parse(Id), Date, "trail_run", "Evening run", Strava),
            (run.Id, run.Date, run.Sport, run.Name, run.Strava));
        var workout = run.Workout;
        Assert.Equal("endurain:" + Id, workout.Id);
        Assert.True(workout.IsRun);
        Assert.Equal(1430, workout.StartMinute);
        Assert.Equal(Run.StartTime, workout.StartTime);
        Assert.Equal((1800d, 1900d, 5000d, 301d, 143d, 120d), (workout.ActiveSeconds, workout.ElapsedSeconds,
            workout.DistanceMeters, workout.Calories, workout.AverageBpm, workout.ElevationGainMeters));
        Assert.Equal((360d, 9d, 165d), (workout.PaceSecondsPerKm, workout.SpeedKph, workout.Cadence));
        Assert.Equal(172, workout.MaxBpm);
        Assert.True(EndurainClient.Matches(run, Run));
        Assert.False(EndurainClient.Matches(run, Run with { Type = "BIKING" }));
        Assert.False(EndurainClient.Matches(run, Run with { DistanceMeters = 3000 }));
        Assert.False(EndurainClient.Matches(run, Run with { StartTime = Run.StartTime?.AddSeconds(91) }));
        var ride = rows[1];
        Assert.Equal(Date.AddDays(1), ride.Date);
        Assert.Equal("STATIONARY_BIKE", ride.Workout.Type);
        Assert.Equal(1410, ride.Workout.StartMinute);
        Assert.Equal(2400, ride.Workout.DurationSeconds);
        Assert.Null(ride.Workout.AverageBpm);
        Assert.Null(ride.Workout.MaxBpm);
        Assert.Null(ride.Name);
        Assert.Null(ride.Strava);
        var cached = JsonSerializer.Serialize(rows);
        Assert.DoesNotContain("private", cached);
        Assert.DoesNotContain(Connection.ApiKey, cached);
    }

    [Fact]
    public async Task KeepsAnOffsetlessWallClockWithoutInventingAMatchableInstant()
    {
        using var http = Fake(_ => Json($$"""
            {"page":1,"total":1,"num_records":200,"next":null,"items":[{"id":"{{Id}}","activity_type":"run",
             "start_time":"2026-03-07T23:50:00","distance":5000,"name":"bad\nname","strava_activity_id":"9007199254740993"}]}
            """));
        var row = Assert.Single(await new EndurainClient(http).ReadHistoryAsync(Connection, Date, Date,
            TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"), default));
        Assert.Equal(Run.StartMinute, row.Workout.StartMinute);
        Assert.Null(row.Workout.StartTime);
        Assert.Null(row.Name);
        Assert.Equal(Strava, row.Strava);
        Assert.False(EndurainClient.Matches(row, Run));
    }

    [Fact]
    public async Task CompleteEmptyHistoryIsAValidSnapshot()
    {
        using var http = Fake(_ => Json("""{"items":[],"total":0,"page":1,"num_records":200,"next":null}"""));
        Assert.Empty(await new EndurainClient(http).ReadHistoryAsync(Connection, Date, Date, TimeZoneInfo.Utc, default));
    }

    [Theory]
    [InlineData("""{"items":[],"page":1,"num_records":200}""")]
    [InlineData("""{"items":[],"total":1,"page":1,"num_records":200}""")]
    [InlineData("""{"items":[],"total":0,"page":1,"num_records":200,"next":2}""")]
    [InlineData("""{"items":[null],"total":1,"page":1,"num_records":1}""")]
    [InlineData("""{"items":[{}],"total":1,"page":1,"num_records":1}""")]
    [InlineData($$"""{"items":[{"id":"{{Id}}","activity_type":"run"}],"total":1,"page":1,"num_records":1}""")]
    [InlineData($$"""{"items":[{"id":"{{Id}}","start_time":"2026-03-07T00:00:00Z"}],"total":1,"page":1,"num_records":1}""")]
    [InlineData($$"""{"items":[{"id":"{{Id}}","activity_type":"run","start_time":"2026-03-07T01:00:00Z"}],"total":20001,"page":1,"num_records":1,"next":2}""")]
    public async Task RejectsMalformedIncompleteOrExcessiveHistoryBeforeRequestingMore(string first)
    {
        using var http = Fake(path =>
        {
            Assert.Contains("page_number=1&", path);
            return Json(first);
        });
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new EndurainClient(http).ReadHistoryAsync(Connection, Date, Date, TimeZoneInfo.Utc, default));
    }

    [Theory]
    [InlineData(2, 2, 1, null, Id)]
    [InlineData(2, 2, 1, null, "00000000-0000-0000-0000-000000000000")]
    [InlineData(2, 3, 1, 3, OtherId)]
    [InlineData(2, 2, 2, null, OtherId)]
    [InlineData(2, 2, 1, 3, OtherId)]
    [InlineData(3, 2, 1, null, OtherId)]
    public async Task InconsistentSecondPageNeverReturnsAPartialSnapshot(int page, int total, int size, int? next, string id)
    {
        using var http = Fake(path =>
        {
            var first = path.Contains("page_number=1&");
            if (!first) Assert.Contains("page_number=2&", path);
            var row = new { id = first ? Id : id, activity_type = "run", start_time = "2026-03-07T12:00:00Z" };
            return Json(JsonSerializer.Serialize(new { items = new[] { row }, page = first ? 1 : page, total = first ? 2 : total,
                num_records = first ? 1 : size, next = first ? 2 : next }));
        });
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new EndurainClient(http).ReadHistoryAsync(Connection, Date, Date, TimeZoneInfo.Utc, default));
    }

    [Fact]
    public async Task ReadsOnlyTheCachedUuidForDetailAndStreams()
    {
        var session = new EndurainSession(Guid.Parse(Id), Date, "run", Run with { Id = "endurain:" + Id }, "Run", null);
        using var http = Fake(path => path switch
        {
            "/" + Id => Json($$"""
                {"id":"{{Id}}","city":"Bath","average_hr":140,"private_notes":"private",
                 "sources":[{"kind":"strava","external_id":"9007199254740993"}]}
                """),
            Streams => Json("""{"offsets_ms":[0,1500],"heart_rate":[null,147],"distance":[0,4]}"""),
            _ => throw new InvalidOperationException(path)
        });
        var activity = await new EndurainClient(http).ReadActivityAsync(Connection, session, default);
        Assert.Equal(new WorkoutLinks(Strava, $"{Connection.BaseUrl}/activity/{Id}"), activity.Links);
        Assert.Equal("Run", activity.Name);
        Assert.Equal("Bath", activity.Location);
        Assert.Equal(140, activity.AverageBpm);
        Assert.Equal([new WorkoutSample(0, 0), new WorkoutSample(1.5, 4, null, 147)], activity.Samples);
        Assert.DoesNotContain("private", JsonSerializer.Serialize(activity));
    }

    [Fact]
    public async Task RejectsMismatchedDetailBeforeReadingAnyStreams()
    {
        var session = new EndurainSession(Guid.Parse(Id), Date, "run", Run with { Id = "endurain:" + Id }, null, Strava);
        using var http = Fake(path =>
        {
            Assert.Equal("/" + Id, path);
            return Json($$"""{"id":"{{OtherId}}"}""");
        });
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            new EndurainClient(http).ReadActivityAsync(Connection, session, default));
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
    private static HttpClient Fake(Func<string, HttpResponseMessage> send, string endpoint = "activities") =>
        new(new Handler(send, endpoint));

    private sealed class Handler(Func<string, HttpResponseMessage> send, string endpoint) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal(Connection.ApiKey, Assert.Single(request.Headers.GetValues("X-API-Key")));
            Assert.Null(request.Headers.Authorization);
            var root = $"{Connection.BaseUrl}/api/v1/{endpoint}";
            var url = request.RequestUri!.AbsoluteUri;
            Assert.StartsWith(root, url);
            Assert.DoesNotContain(Connection.ApiKey, url);
            return Task.FromResult(send(url[root.Length..]));
        }
    }
}
