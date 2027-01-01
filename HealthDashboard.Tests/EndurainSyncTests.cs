using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace HealthDashboard.Tests;

public sealed partial class SignInTests
{
    private const string Site = "https://fitness.example.org";
    private const string ImportedId = "c6486239-d626-49a7-9c5f-e39ab89f61bd";
    private const string SecondId = "862647aa-5b70-43bd-884d-41782269d8bf";

    private static HttpResponseMessage Reply(object value) => new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

    private static object Activity(string id, int ago) => new
    {
        id, activity_type = "ride", start_time = DateTime.UtcNow.Date.AddDays(-ago).AddHours(10),
        distance = 4200, total_elapsed_time = 1200, name = "Private bike ride", city = "Private city"
    };

    private static HttpResponseMessage ActivityPage(params object[] items) =>
        Reply(new { items, page = 1, total = items.Length, num_records = 200 });

    private static HttpResponseMessage Changes(string cursor, bool more, params (string Id, int? Ago)[] rows) =>
        Reply(new
        {
            changes = rows.Select(r => new { id = r.Id, type = "activity", record = r.Ago is int ago ? Activity(r.Id, ago) : null }),
            next_cursor = cursor, has_more = more
        });

    private async Task WaitForImports()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while ((await Dashboard()).GetProperty("syncRunning").GetBoolean())
            await Task.Delay(10, timeout.Token);
    }

    private async Task ConnectEndurain()
    {
        google.ExpectedKey = "test-only-activity-access";
        using var result = await Send("api/endurain/connect", HttpMethod.Post, content:
            JsonContent.Create(new { baseUrl = Site, apiKey = google.ExpectedKey }));
        Assert.Equal(HttpStatusCode.NoContent, result.StatusCode);
        await WaitForImports();
    }

    private async Task<JsonElement> SyncActivities()
    {
        using var result = await Send("api/endurain/sync", HttpMethod.Post);
        result.EnsureSuccessStatusCode();
        await WaitForImports();
        return await Dashboard();
    }

    [Fact]
    public async Task EndurainOnlyActivitiesCanBeOpenedWithoutGoogleActivityAccess()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/endurain/sync", HttpMethod.Post)).StatusCode);
        await SignIn("alice");
        await ConnectEndurain();
        var view = await Dashboard();
        Assert.DoesNotContain("activity", view.GetProperty("grants").GetRawText());
        var day = Assert.Single(view.GetProperty("days").EnumerateArray());
        Assert.Equal(15, day.GetProperty("workoutMinutes").GetDouble());
        Assert.Equal(JsonValueKind.Null, day.GetProperty("steps").ValueKind);
        var workout = Assert.Single(day.GetProperty("workouts").EnumerateArray());
        var id = workout.GetProperty("id").GetString();
        Assert.Equal("endurain:" + ImportedId, id);
        Assert.Equal("endurain", workout.GetProperty("source").GetString());
        Assert.Equal(Site + "/activity/" + ImportedId, workout.GetProperty("sourceLinks").GetProperty("endurain").GetString());
        using var detail = await Send("api/workouts/endurain", HttpMethod.Post, content: JsonContent.Create(new { id }));
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        Assert.Contains("142", await detail.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.NotFound, (await Send("api/workouts/telemetry", HttpMethod.Post, content: JsonContent.Create(new { id }))).StatusCode);
        var before = google.EndurainCalls;
        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        var other = await Send("api/workouts/endurain", HttpMethod.Post, content: JsonContent.Create(new { id }));
        Assert.Equal(JsonValueKind.Null, (await other.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("activity").ValueKind);
        Assert.Equal(before, google.EndurainCalls);
    }

    [Fact]
    public async Task GoogleCanCatchUpAndDisappearWithoutDuplicatingOrErasingTheImportedWorkout()
    {
        google.IncludeActivity = true;
        google.HideWorkouts = true;
        await SignIn("alice");
        await ConnectEndurain();

        static JsonElement RunDay(JsonElement dashboard) => Assert.Single(dashboard.GetProperty("days").EnumerateArray(),
            day => day.GetProperty("workouts").ValueKind == JsonValueKind.Array);
        static JsonElement Run(JsonElement day) => Assert.Single(day.GetProperty("workouts").EnumerateArray(),
            workout => workout.GetProperty("isRun").GetBoolean());

        var original = RunDay(await Dashboard(sync: true));
        Assert.Equal(1, original.GetProperty("workoutCount").GetDouble());
        Assert.Equal("endurain", Run(original).GetProperty("source").GetString());
        google.HideWorkouts = false;
        var combined = RunDay(await Dashboard(sync: true));
        Assert.Equal(2, combined.GetProperty("workoutCount").GetDouble()); // Run + Google yoga.
        Assert.Equal(30, combined.GetProperty("workoutMinutes").GetDouble());
        Assert.Equal(FakeGoogle.RunId, Run(combined).GetProperty("id").GetString());
        Assert.Equal("both", Run(combined).GetProperty("source").GetString());
        Assert.Equal("automatic", Run(combined).GetProperty("match").GetString());
        var saved = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(saved.Owners());
        Assert.Single(saved.ReadWithActivities(owner)!.ImportedActivities);
        Assert.All(saved.Read(owner)!.Days.SelectMany(d => d.Workouts ?? []), w => Assert.Null(w.Source));

        async Task<JsonElement> Link(WorkoutLinks links)
        {
            using var response = await Send("api/workouts/links", HttpMethod.Post, content:
                JsonContent.Create(new { id = FakeGoogle.RunId, links }));
            Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
            return RunDay(await Dashboard());
        }
        var split = await Link(new(null, null, Separate: true));
        Assert.Equal(3, split.GetProperty("workoutCount").GetDouble());
        var paired = await Link(new("https://www.strava.com/activities/4832123456789876", null));
        Assert.Equal("strava", Run(paired).GetProperty("match").GetString());
        paired = await Link(new(null, Site + "/activity/" + ImportedId));
        Assert.Equal("link", Run(paired).GetProperty("match").GetString());
        google.HideWorkouts = true;
        var remaining = RunDay(await Dashboard(sync: true));
        Assert.Equal("endurain", Run(remaining).GetProperty("source").GetString());
        google.HideWorkouts = false;
        await Dashboard(sync: true);
        using var disconnect = await Send("api/endurain/disconnect", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.NoContent, disconnect.StatusCode);
        var after = RunDay(await Dashboard());
        Assert.Equal(FakeGoogle.RunId, Run(after).GetProperty("id").GetString());
        Assert.DoesNotContain(ImportedId, after.GetRawText());
        Assert.Empty(saved.ReadWithActivities(owner)!.ImportedActivities);
    }

    [Fact]
    public async Task CursorSyncFindsAWeekLateActivityWithoutDuplicatingItOrReplacingCommittedSummaries()
    {
        await SignIn("alice");
        await ConnectEndurain();
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var original = store.ReadMetadata(owner)!.EndurainSync!;
        Assert.NotNull(original.Cursor);
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var cursors = new List<string>();
        var filters = new List<(DateOnly Start, DateOnly End)>();
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (uri.AbsolutePath == "/api/v1/sync")
            {
                cursors.Add(query["cursor"].ToString());
                return Task.FromResult(Changes($"delta-{cursors.Count}", false));
            }
            filters.Add((DateOnly.Parse(query["start_date"].ToString()), DateOnly.Parse(query["end_date"].ToString())));
            return Task.FromResult(ActivityPage(Activity(SecondId, 7),
                filters.Count == 1 ? Activity(Guid.NewGuid().ToString(), 8) : Activity(ImportedId, 3)));
        };

        Assert.Equal(2, (await SyncActivities()).GetProperty("endurain").GetProperty("imported").GetInt32());
        await Dashboard(sync: true);
        var saved = store.ReadWithActivities(owner)!;
        Assert.Equal([original.Cursor, "delta-1"], cursors);
        Assert.Equal(2, filters.Count);
        Assert.All(filters, window => Assert.Equal((today.AddDays(-8), today.AddDays(1)), window));
        Assert.Null(saved.EndurainSync!.Error);
        Assert.Equal("delta-2", saved.EndurainSync.Cursor);
        Assert.Equal(original.Coverage, saved.EndurainSync.Coverage);
        Assert.Equal(2, saved.ImportedActivities.Count);
        Assert.Contains(saved.ImportedActivities, a => a.Id.ToString() == ImportedId && a.Sport == "run");
        Assert.Contains(saved.ImportedActivities, a => a.Id.ToString() == SecondId && a.Date == today.AddDays(-7));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 10)]
    [InlineData(30, 14)]
    public async Task ScheduledEndurainLookbackUsesLocalDatesAndStopsAtItsOwnImportStart(int lookback, int expected)
    {
        await SignIn("alice", "America/Los_Angeles");
        var now = new DateTimeOffset(2026, 3, 9, 5, 30, 0, TimeSpan.Zero);
        var today = new DateOnly(2026, 3, 8);
        var history = new SyncRange(today.AddDays(-14), today);
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var account = store.ReadMetadata(owner)!;
        google.ExpectedKey = "test-only-activity-access";
        store.SaveMetadata(owner, account with
        {
            SyncLookbackDays = lookback, Endurain = new(Site, google.ExpectedKey),
            EndurainSync = new(Guid.NewGuid(), [history], Cursor: "prior", IncludesMaxBpm: true,
                HistoryDays: history.Days, HistoryFrom: history.From)
        });
        google.ReadEndurain = (request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/api/v1/sync") return Task.FromResult(Changes("later", false));
            var query = QueryHelpers.ParseQuery(request.RequestUri.Query);
            Assert.Equal(today.AddDays(-expected - 1), DateOnly.Parse(query["start_date"].ToString()));
            Assert.Equal(today.AddDays(1), DateOnly.Parse(query["end_date"].ToString()));
            object Ride(string id, int ago) => new { id, activity_type = "ride", start_time = now.AddDays(-ago) };
            return Task.FromResult(ActivityPage(Ride(ImportedId, expected), Ride(SecondId, expected + 1)));
        };
        using var config = new ConfigurationManager { ["HealthDashboard:Google:AllowedEmails"] = account.Email };
        var accounts = ActivatorUtilities.CreateInstance<HealthAccounts>(app.Services,
            new DashboardSettings(config), new WeightClock(now));
        await accounts.SyncEndurainAsync(owner, scheduled: true, recheck: false, default);
        var saved = store.ReadWithActivities(owner)!;
        Assert.Null(saved.EndurainSync!.Error);
        Assert.Equal(today.AddDays(-expected), Assert.Single(saved.ImportedActivities).Date);
    }

    [Fact]
    public async Task FailedRecentListKeepsTheCommittedCursorAndRetryCannotUndoFeedEditsOrDeletions()
    {
        await SignIn("alice");
        var lists = 0;
        var untouched = Guid.NewGuid().ToString();
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (uri.AbsolutePath == "/api/v1/sync")
                return Task.FromResult(query.GetValueOrDefault("cursor").ToString() switch
                {
                    "" => Changes("initial", false, (ImportedId, 2), (SecondId, 4), (untouched, 1)),
                    "initial" => Changes("edited", false, (ImportedId, 45), (SecondId, null)),
                    "edited" => Changes("recovered", false),
                    _ => throw new InvalidOperationException("Unexpected cursor")
                });
            if (!query.ContainsKey("start_date")) return Task.FromResult(ActivityPage());
            return Task.FromResult(++lists == 1 ? new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
                : ActivityPage(Activity(ImportedId, 2), Activity(SecondId, 4)));
        };
        await ConnectEndurain();
        Assert.Equal(0, lists);
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var before = store.ReadMetadata(owner)!.EndurainSync!;
        await SyncActivities();
        var failed = store.ReadWithActivities(owner)!;
        Assert.NotNull(failed.EndurainSync!.Error);
        Assert.Equal("edited", failed.EndurainSync.Cursor);
        Assert.Equal(before.LastSyncedAt, failed.EndurainSync.LastSyncedAt);
        Assert.Equal(2, failed.ImportedActivities.Count);
        Assert.Contains(failed.ImportedActivities, a => a.Id.ToString() == untouched);
        var edited = Assert.Single(failed.ImportedActivities, a => a.Id.ToString() == ImportedId);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-45), edited.Date);
        await SyncActivities();
        var recovered = store.ReadWithActivities(owner)!;
        Assert.Equal(2, lists);
        Assert.Null(recovered.EndurainSync!.Error);
        Assert.Equal("recovered", recovered.EndurainSync.Cursor);
        Assert.Equal(failed.ImportedActivities, recovered.ImportedActivities);
    }

    [Fact]
    public async Task AStaleLookbackCannotRestoreDeletedActivitiesAfterAFeedRebuild()
    {
        await SignIn("alice");
        var pages = 0;
        var lists = 0;
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/activities"))
            {
                if (!QueryHelpers.ParseQuery(uri.Query).ContainsKey("start_date")) return Task.FromResult(ActivityPage());
                lists++;
                return Task.FromResult(ActivityPage(Activity(ImportedId, 1), Activity(SecondId, 2)));
            }
            return Task.FromResult(++pages switch
            {
                1 => Changes("one", false, (ImportedId, 1), (SecondId, 2)),
                2 => Changes("two", false, (ImportedId, null)),
                3 => new HttpResponseMessage(HttpStatusCode.Gone),
                4 => Changes("rebuilt", false),
                5 => Changes("unchanged", false),
                _ => Changes("recreated", false, (ImportedId, 1))
            });
        };
        await ConnectEndurain();
        foreach (var expected in new[] { 1, 0, 0, 1 })
        {
            var status = (await SyncActivities()).GetProperty("endurain");
            Assert.Null(status.GetProperty("error").GetString());
            Assert.Equal(expected, status.GetProperty("imported").GetInt32());
        }
        Assert.Equal(3, lists);
    }

    [Fact]
    public async Task ActivityEditsAndDeletesResumeAtTheLastCommittedPageAndExpiredCursorsRebuildSafely()
    {
        await SignIn("alice");
        var attempts = 0;
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/activities")) return Task.FromResult(Reply(new { items = Array.Empty<object>() }));
            Assert.Equal("/api/v1/sync", uri.AbsolutePath);
            var query = QueryHelpers.ParseQuery(uri.Query);
            Assert.Equal("activity", query["types"].ToString());
            return Task.FromResult((++attempts, query.GetValueOrDefault("cursor").ToString()) switch
            {
                (1, "") => Changes("cursor-a", true, (ImportedId, 8), (SecondId, 5)),
                (2, "cursor-a") => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable),
                (3, "cursor-a") => Changes("cursor-b", false, (ImportedId, 35), (SecondId, null)),
                (4, "cursor-b") => new HttpResponseMessage(HttpStatusCode.Gone),
                (5, "") => Changes("cursor-c", true, (SecondId, 86)),
                (6, "cursor-c") => Reply(new { changes = Array.Empty<object>() }),
                (7, "cursor-c") => Changes("cursor-d", false),
                _ => throw new InvalidOperationException("Unexpected cursor")
            });
        };
        await ConnectEndurain();
        var store = new AccountStore(app.Services.GetRequiredService<DashboardSettings>());
        var owner = Assert.Single(store.Owners());
        var interrupted = store.ReadWithActivities(owner)!;
        Assert.Equal(2, interrupted.ImportedActivities.Count);
        Assert.Equal("cursor-a", interrupted.EndurainSync!.Cursor);
        Assert.NotNull(interrupted.EndurainSync.Error);
        var edited = await SyncActivities();
        var reading = Assert.Single(store.ReadWithActivities(owner)!.ImportedActivities);
        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-35), reading.Date);
        Assert.Equal(ImportedId, reading.Id.ToString());
        Assert.DoesNotContain("cursor-b", edited.GetRawText());
        Assert.DoesNotContain("Private city", edited.GetRawText());
        var partial = await SyncActivities();
        Assert.Equal(2, partial.GetProperty("endurain").GetProperty("imported").GetInt32());
        Assert.NotNull(partial.GetProperty("endurain").GetProperty("error").GetString());
        var completed = await SyncActivities();
        Assert.Equal(7, attempts);
        Assert.Null(completed.GetProperty("endurain").GetProperty("error").GetString());
        Assert.Equal(SecondId, Assert.Single(store.ReadWithActivities(owner)!.ImportedActivities).Id.ToString());
        var disk = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Database));
        foreach (var text in new[] { "Private bike ride", SecondId, "cursor-d" }) Assert.DoesNotContain(text, disk);
    }

    [Fact]
    public async Task LegacyActivitiesBackfillMaximumPulseOnceAndThenResumeUsingTheNewCursor()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var history = new EndurainHistory(Guid.NewGuid(), [new(today.AddDays(-364), today)], Cursor: "old", HistoryDays: 365);
        google.ExpectedKey = "test-only-activity-access";
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with
        {
            Endurain = new(Site, google.ExpectedKey), EndurainSync = history
        });
        var cursors = new List<string>();
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/activities")) return Task.FromResult(ActivityPage());
            Assert.Equal("/api/v1/sync", uri.AbsolutePath);
            cursors.Add(QueryHelpers.ParseQuery(uri.Query).GetValueOrDefault("cursor").ToString());
            var record = new { id = ImportedId, activity_type = "run", start_time = DateTime.UtcNow.AddDays(-180),
                total_timer_time = 1500, average_hr = 128, max_hr = 172, calories = 647 };
            return Task.FromResult(cursors.Count == 1 ? Reply(new
            {
                changes = new[] { new { type = "activity", id = ImportedId, record } }, has_more = false, next_cursor = "updated"
            }) : Changes("next", false));
        };
        var imported = await SyncActivities();
        Assert.Equal(365, imported.GetProperty("endurain").GetProperty("historyDays").GetInt32());
        Assert.Equal(1, google.EndurainCalls);
        var refreshed = await SyncActivities();
        var workout = Assert.Single(Assert.Single(refreshed.GetProperty("days").EnumerateArray())
            .GetProperty("workouts").EnumerateArray());
        Assert.Equal(172, workout.GetProperty("maxBpm").GetDouble());
        Assert.Equal(128, workout.GetProperty("averageBpm").GetDouble());
        Assert.Equal(["", "updated"], cursors);
        Assert.Equal(3, google.EndurainCalls);
    }

    [Fact]
    public async Task ALongSnapshotResumesAfterThePageBudgetWithoutDroppingRowsOrClaimingCoverage()
    {
        await SignIn("alice");
        var pages = 0;
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath.EndsWith("/activities")) return Task.FromResult(Reply(new { items = Array.Empty<object>() }));
            var cursor = QueryHelpers.ParseQuery(uri.Query).GetValueOrDefault("cursor").ToString();
            Assert.Equal(pages == 0 ? "" : $"delta-{pages}", cursor);
            pages++;
            return Task.FromResult(Changes($"delta-{pages}", pages < 81, (pages == 81 ? SecondId : ImportedId, 7)));
        };
        await ConnectEndurain();
        var first = (await Dashboard()).GetProperty("endurain");
        Assert.Equal(80, pages);
        Assert.Equal(1, first.GetProperty("imported").GetInt32());
        Assert.True(first.GetProperty("pending").GetBoolean());
        Assert.Equal(0, first.GetProperty("checkedDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("lastSyncedAt").ValueKind);
        var complete = (await SyncActivities()).GetProperty("endurain");
        Assert.Equal(81, pages);
        Assert.Equal(2, complete.GetProperty("imported").GetInt32());
        Assert.False(complete.GetProperty("pending").GetBoolean());
        Assert.Equal(90, complete.GetProperty("checkedDays").GetInt32());
        Assert.Equal(JsonValueKind.Null, complete.GetProperty("error").ValueKind);
    }

    [Fact]
    public async Task OwnerListsFillHistoryGapsWithoutReplacingAnIncompleteRange()
    {
        await SignIn("alice");
        var filters = new List<(DateOnly Start, DateOnly End)>();
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var incomplete = false;
        var removed = false;
        var feedRequests = 0;
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v1/sync")
            {
                feedRequests++;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }
            var query = QueryHelpers.ParseQuery(uri.Query);
            if (!query.ContainsKey("start_date"))
                return Task.FromResult(Reply(new { items = Array.Empty<object>() }));
            var start = DateOnly.Parse(query["start_date"].ToString());
            var end = DateOnly.Parse(query["end_date"].ToString());
            filters.Add((start, end));
            var items = new List<object>();
            if (start <= today.AddDays(-7) && end >= today.AddDays(-7) && !removed) items.Add(Activity(ImportedId, 7));
            if (start <= today.AddDays(-52) && end >= today.AddDays(-52)) items.Add(Activity(SecondId, 52));
            return Task.FromResult(Reply(new { items, page = 1, total = items.Count + (incomplete ? 1 : 0), num_records = 200 }));
        };
        await ConnectEndurain();
        Assert.Equal(2, (await Dashboard()).GetProperty("endurain").GetProperty("imported").GetInt32());
        Assert.True(filters.Count >= 3);
        filters.Clear();
        removed = true;
        incomplete = true;
        var partial = await SyncActivities();
        Assert.NotNull(partial.GetProperty("endurain").GetProperty("error").GetString());
        Assert.Equal(2, partial.GetProperty("endurain").GetProperty("imported").GetInt32());
        Assert.Equal((today.AddDays(-8), today.AddDays(1)), Assert.Single(filters));
        incomplete = false;
        var complete = await SyncActivities();
        Assert.Equal(1, complete.GetProperty("endurain").GetProperty("imported").GetInt32());
        Assert.Contains(SecondId, complete.GetRawText());
        Assert.Equal(1, feedRequests);
    }

    [Fact]
    public async Task OlderEndurainHistoryRemainsAvailableWhenTheImportRangeIsShortened()
    {
        await SignIn("alice");
        await Dashboard(sync: true);
        var feed = 0;
        google.ReadEndurain = (request, _) =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/api/v1/sync")
                return Task.FromResult(Changes($"delta-{++feed}", false, (ImportedId, 1)));
            return Task.FromResult(Reply(new { items = new[] { Activity(SecondId, 145) }, total = 1, page = 1, num_records = 200 }));
        };
        await ConnectEndurain();
        var originalCalls = google.SleepFilters.Count;
        using var response = await Send("api/endurain/sync", HttpMethod.Post, content: JsonContent.Create(new { historyDays = 180 }));
        response.EnsureSuccessStatusCode();
        await WaitForImports();
        Assert.Equal(originalCalls, google.SleepFilters.Count);
        var expanded = await Dashboard(sync: true);
        Assert.Equal(180, expanded.GetProperty("calendarDays").GetInt32());
        Assert.Equal(90, expanded.GetProperty("historyDays").GetInt32());
        Assert.Contains(SecondId, expanded.GetRawText());
        Assert.False(expanded.GetProperty("endurain").GetProperty("followsGoogle").GetBoolean());
        using var reset = await Send("api/endurain/sync", HttpMethod.Post, content: JsonContent.Create(new { historyDays = 0 }));
        reset.EnsureSuccessStatusCode();
        await WaitForImports();
        var retained = await Dashboard();
        Assert.Equal(146, retained.GetProperty("calendarDays").GetInt32());
        Assert.Equal(90, retained.GetProperty("endurain").GetProperty("historyDays").GetInt32());
        Assert.True(retained.GetProperty("endurain").GetProperty("followsGoogle").GetBoolean());
        Assert.Contains(SecondId, retained.GetRawText());
        Assert.Contains(ImportedId, retained.GetRawText());
    }

    [Fact]
    public async Task RestartingEndurainKeepsTheSavedSnapshotUntilItFinishesAndUpsertsById()
    {
        await SignIn("alice");
        var pages = 0;
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        google.ReadEndurain = async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/activities")) return Reply(new { items = Array.Empty<object>() });
            var cursor = QueryHelpers.ParseQuery(request.RequestUri.Query).GetValueOrDefault("cursor").ToString();
            switch (++pages)
            {
                case 1: return Changes("original", false, (ImportedId, 4), (SecondId, 300));
                case 2:
                    Assert.Empty(cursor);
                    return Changes("new", true, (ImportedId, 3));
                case 3:
                    blocked.SetResult();
                    await Task.Delay(Timeout.Infinite, ct);
                    throw new InvalidOperationException();
                default:
                    Assert.Equal("new", cursor);
                    return Changes("finished", false, (SecondId, 300));
            }
        };
        await ConnectEndurain();
        var before = await Dashboard();
        Assert.Equal(301, before.GetProperty("calendarDays").GetInt32());
        var start = before.GetProperty("today").Deserialize<DateOnly>().AddDays(-400);
        using var restart = await Send("api/endurain/sync", HttpMethod.Post,
            content: JsonContent.Create(new { historyFrom = start, restartHistory = true }));
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var running = await Dashboard();
        var id = running.GetProperty("syncRuns")[0].GetProperty("id").GetGuid();
        Assert.Equal(2, running.GetProperty("endurain").GetProperty("imported").GetInt32());
        using var stop = await Send("api/sync/stop", HttpMethod.Post, content: JsonContent.Create(new { source = "endurain", id }));
        await WaitForImports();
        Assert.Equal("stopped", (await Dashboard()).GetProperty("syncRuns")[0].GetProperty("outcome").GetString());
        using var resume = await Send("api/endurain/sync", HttpMethod.Post, content: JsonContent.Create(new { resumeHistory = true }));
        await WaitForImports();
        var complete = await Dashboard();
        var latest = complete.GetProperty("syncRuns")[0];
        Assert.Equal("complete", latest.GetProperty("outcome").GetString());
        Assert.Equal(401, latest.GetProperty("checked").GetInt32());
        Assert.Equal(2, complete.GetProperty("endurain").GetProperty("imported").GetInt32());
        Assert.Equal(2, complete.GetProperty("days").GetArrayLength());
        Assert.Equal(4, pages);
    }

    [Fact]
    public async Task InFlightEndurainChangesCannotRestoreADisconnectedSource()
    {
        await SignIn("alice");
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        google.ReadEndurain = async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/activities")) return Reply(new { items = Array.Empty<object>() });
            blocked.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Changes("invalidated", false, (ImportedId, 2));
        };
        google.ExpectedKey = "test-only-activity-access";
        using var response = await Send("api/endurain/connect", HttpMethod.Post, content:
            JsonContent.Create(new { baseUrl = Site, apiKey = google.ExpectedKey }));
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        try
        {
            var status = await (await Send("api/sync/status")).Content.ReadFromJsonAsync<JsonElement>();
            Assert.True(status.GetProperty("syncRunning").GetBoolean());
            Assert.False(status.GetProperty("googleRunning").GetBoolean());
            Assert.True(status.GetProperty("endurainRunning").GetBoolean());
            Assert.Equal(0, status.GetProperty("endurain").GetProperty("checkedDays").GetInt32());
            Assert.Equal(HttpStatusCode.Conflict, (await Send("api/endurain/sync", HttpMethod.Post)).StatusCode);
            using var disconnect = await Send("api/endurain/disconnect", HttpMethod.Post).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(HttpStatusCode.NoContent, disconnect.StatusCode);
        }
        finally { release.SetResult(); }
        await WaitForImports();
        var view = await Dashboard();
        Assert.Equal(JsonValueKind.Null, view.GetProperty("endurainUrl").ValueKind);
        Assert.Empty(view.GetProperty("days").EnumerateArray());
        Assert.DoesNotContain(ImportedId, view.GetRawText());
    }
}
