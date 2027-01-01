using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace HealthDashboard.Tests;

public sealed partial class SignInTests
{
    private async Task<JsonElement> ResumeGoogle()
    {
        using var response = await Send("api/sync", HttpMethod.Post, content: JsonContent.Create(new { resumeHistory = true }));
        response.EnsureSuccessStatusCode();
        await WaitForImports();
        return await Dashboard();
    }

    private static SyncRange SleepRange(HttpRequestMessage request)
    {
        var bounds = QueryHelpers.ParseQuery(request.RequestUri!.Query)["filter"].ToString().Split('"');
        return new(DateOnly.Parse(bounds[1]), DateOnly.Parse(bounds[3]).AddDays(-1));
    }

    private sealed class HistoryClock : TimeProvider
    {
        public long Seconds { get; set; }
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Fact]
    public async Task RegularSyncLookbackIsAccountScopedAndCatchesAnActivityAFullWeekLate()
    {
        Task<HttpResponseMessage> Settings(object value) =>
            Send("api/sync/settings", HttpMethod.Post, content: JsonContent.Create(value));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Settings(new { lookbackDays = 1 })).StatusCode);
        google.IncludeActivity = google.HideWorkouts = true;
        google.WorkoutDaysAgo = 7;
        await SignIn("alice");
        var before = await Dashboard(sync: true);
        var today = before.GetProperty("today").Deserialize<DateOnly>();
        Assert.DoesNotContain(FakeGoogle.RunId, before.GetRawText());
        Assert.Equal(7, before.GetProperty("defaultSyncLookbackDays").GetInt32());
        foreach (var bad in new object[] { new { }, new { lookbackDays = -1 }, new { lookbackDays = 31 }, new { lookbackDays = 1.5 } })
            Assert.Equal(HttpStatusCode.BadRequest, (await Settings(bad)).StatusCode);
        google.ExerciseFilters.Clear();
        google.HideWorkouts = false;
        Assert.Equal(HttpStatusCode.NoContent, (await Settings(new { lookbackDays = 0 })).StatusCode);
        Assert.Empty(google.ExerciseFilters);
        var recent = await Dashboard(sync: true);
        Assert.DoesNotContain(FakeGoogle.RunId, recent.GetRawText());
        Assert.Contains(today.ToString("yyyy-MM-dd"), Assert.Single(google.ExerciseFilters));
        Assert.Equal(1, recent.GetProperty("syncHistory")[0].GetProperty("windowDays").GetInt32());
        Assert.Equal(0, recent.GetProperty("syncHistory")[0].GetProperty("historyDaysRead").GetInt32());

        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        Assert.Equal(JsonValueKind.Null, (await Dashboard()).GetProperty("syncLookbackDays").ValueKind);
        await Send("api/logout", HttpMethod.Post);
        await SignIn("alice");
        Assert.Equal(0, (await Dashboard()).GetProperty("syncLookbackDays").GetInt32());
        Assert.Equal(HttpStatusCode.NoContent, (await Settings(new { lookbackDays = (int?)null })).StatusCode);
        google.ExerciseFilters.Clear();
        var caught = await Dashboard(sync: true);
        Assert.Equal(JsonValueKind.Null, caught.GetProperty("syncLookbackDays").ValueKind);
        Assert.Contains(today.AddDays(-7).ToString("yyyy-MM-dd"), Assert.Single(google.ExerciseFilters));
        Assert.Contains(FakeGoogle.RunId, caught.GetRawText());
        Assert.Equal(before.GetProperty("historyDays").GetInt32(), caught.GetProperty("historyDays").GetInt32());
        Assert.Equal(0, caught.GetProperty("syncHistory")[0].GetProperty("newChecks").GetInt32());
        var status = await (await Send("api/sync/status?brief=true")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(caught.GetProperty("syncRuns")[0].GetProperty("id").GetGuid(), status.GetProperty("latestRunId").GetGuid());
        Assert.Equal(today, status.GetProperty("today").Deserialize<DateOnly>());
        Assert.False(status.TryGetProperty("syncRuns", out _));
        Assert.False(status.TryGetProperty("days", out _));
    }

    [Fact]
    public async Task AnInterruptedWorkerIsNotShownAsRunningAndCanResumeFromItsStoredCheckpoint()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with
        {
            SyncRuns = [new(Guid.NewGuid(), "google", "import", today.AddDays(-89), today, DateTimeOffset.UtcNow)],
            Coverage = new Dictionary<string, SyncRange[]> { ["sleep"] = [new(today.AddDays(-81), today)] }
        });
        var idle = await (await Send("api/sync/status")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(idle.GetProperty("syncRunning").GetBoolean());
        Assert.Equal("interrupted", idle.GetProperty("syncRuns")[0].GetProperty("outcome").GetString());
        var resumed = await ResumeGoogle();
        Assert.Single(google.SleepFilters);
        Assert.Equal("complete", resumed.GetProperty("syncRuns")[0].GetProperty("outcome").GetString());
        Assert.Equal("interrupted", resumed.GetProperty("syncRuns")[1].GetProperty("outcome").GetString());
        Assert.Equal(8, resumed.GetProperty("syncHistory")[0].GetProperty("newChecks").GetInt32());
    }

    [Fact]
    public async Task StopIsScopedToTheActiveRunAndResumeKeepsCommittedBatches()
    {
        await SignIn("alice");
        var before = await Dashboard(sync: true);
        var previous = before.GetProperty("days").GetRawText();
        var today = before.GetProperty("today").Deserialize<DateOnly>();
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var blocked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var requests = new List<SyncRange>();
        google.ReadHealth = async (request, ct) =>
        {
            var range = SleepRange(request);
            requests.Add(range);
            if (requests.Count == 2)
            {
                blocked.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
            }
            return Reply(new { });
        };
        browser.DefaultRequestHeaders.Add("Prefer", "respond-async");
        Task<HttpResponseMessage> Start(object options) => Send("api/sync", HttpMethod.Post, content: JsonContent.Create(options));
        Task<HttpResponseMessage> Stop(string source, Guid id) =>
            Send("api/sync/stop", HttpMethod.Post, content: JsonContent.Create(new { source, id }));
        using var restart = await Start(new { restartHistory = true });
        await blocked.Task.WaitAsync(TimeSpan.FromSeconds(3));
        var active = (await Dashboard()).GetProperty("syncRuns")[0];
        Assert.Equal("restart", active.GetProperty("action").GetString());
        Assert.Equal("running", active.GetProperty("outcome").GetString());
        Assert.Equal(8, (await Dashboard()).GetProperty("historyProgress").GetProperty("checked").GetInt32());
        var id = active.GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.Conflict, (await Start(new { restartHistory = true })).StatusCode);
        await Stop("withings", id);
        await Stop("google", Guid.NewGuid());
        Assert.True((await Dashboard()).GetProperty("googleRunning").GetBoolean());
        await Send("api/logout", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Stop("google", id)).StatusCode);
        await SignIn("bob");
        Assert.Empty((await Dashboard()).GetProperty("syncRuns").EnumerateArray());
        await Stop("google", id);
        Assert.True(app.Services.GetRequiredService<SyncWorker>().IsRunning(owner));
        await Send("api/logout", HttpMethod.Post);
        await SignIn("alice");
        await Stop("google", id);
        await WaitForImports();
        var stopped = new AccountStore(app.Services.GetRequiredService<DashboardSettings>()).Read(owner)!;
        Assert.Equal("stopped", stopped.SyncRuns![0].Outcome);
        Assert.Equal(8, stopped.SyncRuns[0].Checked);
        Assert.NotNull(stopped.SyncRuns[0].FinishedAt);
        Assert.Equal(90, stopped.Days.Count);
        Assert.Equal(8, Assert.Single(stopped.Coverage!["sleep"]).Days);
        var scheduled = ActivatorUtilities.CreateInstance<HealthAccounts>(app.Services, new DashboardSettings(
            new Microsoft.Extensions.Configuration.ConfigurationManager { ["HealthDashboard:Google:AllowedEmails"] = stopped.Email }));
        store.SaveMetadata(owner, stopped with { LastAttempt = DateTimeOffset.UnixEpoch });
        await scheduled.SyncAsync(owner, true, default);
        Assert.Equal(2, requests.Count);
        var resumed = await ResumeGoogle();
        Assert.Equal(requests[1], requests[2]);
        Assert.Equal(90, resumed.GetProperty("historyProgress").GetProperty("checked").GetInt32());
        var completed = resumed.GetProperty("syncRuns")[0];
        Assert.Equal("resume", completed.GetProperty("action").GetString());
        Assert.Equal("complete", completed.GetProperty("outcome").GetString());
        Assert.Equal(90, completed.GetProperty("checked").GetInt32());
        Assert.Equal(90, resumed.GetProperty("days").GetArrayLength());
        Assert.NotEqual(previous, resumed.GetProperty("days").GetRawText());
        var repeated = await ResumeGoogle();
        Assert.Equal(resumed.GetProperty("days").GetRawText(), repeated.GetProperty("days").GetRawText());
        Assert.Equal(5, requests.Count);
        Assert.Equal(today, requests[0].Through);
    }

    [Fact]
    public async Task StoppingWithingsDoesNotStopGoogleAndRestartUpdatesTheSameMeasurement()
    {
        await SignIn("alice");
        google.WithingsRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        google.SleepRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.DefaultRequestHeaders.Add("Prefer", "respond-async");
        Assert.EndsWith("withings-connected", (await Send(await WithingsChallenge())).Headers.Location!.OriginalString);
        await google.WithingsStarted.Task.WaitAsync(TimeSpan.FromSeconds(3));
        using var start = await Send("api/sync", HttpMethod.Post);
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var worker = app.Services.GetRequiredService<SyncWorker>();
        try
        {
            var pending = worker.StartWithingsAsync(owner);
            var active = (await Dashboard()).GetProperty("syncRuns").Deserialize<SyncRun[]>(JsonSerializerOptions.Web)!;
            var withings = Assert.Single(active, run => run.Source == "withings");
            Assert.Equal(2, active.Count(run => run.Outcome == "running"));
            using var stop = await Send("api/sync/stop", HttpMethod.Post,
                content: JsonContent.Create(new { withings.Source, withings.Id }));
            stop.EnsureSuccessStatusCode();
            await pending.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.True(worker.State(owner).Google);
            Assert.False(worker.State(owner).Withings);
        }
        finally
        {
            google.WithingsRelease.SetResult();
            google.SleepRelease.SetResult();
        }
        await WaitForImports();
        var date = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-95);
        foreach (var restartHistory in new[] { false, true })
        {
            using var sync = await Send("api/withings/sync", HttpMethod.Post,
                content: JsonContent.Create(new { historyFrom = date, restartHistory }));
            sync.EnsureSuccessStatusCode();
            await WaitForImports();
            var saved = store.Read(owner)!;
            Assert.Equal(96, saved.SyncRuns![0].Checked);
            Assert.Equal("complete", saved.SyncRuns[0].Outcome);
            Assert.Single(saved.Days.SelectMany(day => day.Withings ?? []));
        }
    }

    [Fact]
    public async Task ACustomStartChecksTheSelectedDatesWithoutErasingAnEarlierArchive()
    {
        await SignIn("alice");
        var today = (await Dashboard()).GetProperty("today").Deserialize<DateOnly>();
        var start = today.AddDays(-102);
        Task<HttpResponseMessage> Change(object request) =>
            Send("api/sync", HttpMethod.Post, content: JsonContent.Create(request));
        foreach (var invalid in new object[] { new { historyFrom = today.AddDays(1) }, new { historyFrom = "1969-01-01" },
            new { historyFrom = start, historyDays = 120 }, new { historyFrom = start, resumeHistory = true } })
            Assert.Equal(HttpStatusCode.BadRequest, (await Change(invalid)).StatusCode);
        Assert.Empty(google.SleepFilters);
        using var response = await Change(new { historyFrom = start });
        response.EnsureSuccessStatusCode();
        await WaitForImports();
        var view = await Dashboard();
        var progress = view.GetProperty("historyProgress");
        Assert.Equal(103, progress.GetProperty("total").GetInt32());
        Assert.Equal(103, Assert.Single(progress.GetProperty("metrics").EnumerateArray()).GetProperty("checkedDays").GetInt32());
        using var smaller = await Change(new { historyFrom = today.AddDays(-4) });
        smaller.EnsureSuccessStatusCode();
        await WaitForImports();
        view = await Dashboard();
        Assert.Equal(5, view.GetProperty("historyDays").GetInt32());
        Assert.Equal(103, view.GetProperty("calendarDays").GetInt32());
        Assert.Equal(start, view.GetProperty("days")[0].GetProperty("date").Deserialize<DateOnly>());
        google.SleepFilters.Clear();
        using var restored = await Change(new { historyFrom = start });
        restored.EnsureSuccessStatusCode();
        await WaitForImports();
        Assert.Single(google.SleepFilters);
    }

    [Fact]
    public async Task NewDatesExtendTheArchiveWithoutLosingTheOldestWorkoutLinksOrManualReadings()
    {
        google.IncludeActivity = true;
        google.WorkoutDaysAgo = 729;
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var now = DateTimeOffset.UtcNow;
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var start = today.AddDays(-729);
        var workout = new SyncRange(start, today);
        using var http = google.CreateClient("health");
        var result = await new GoogleHealthClient(http).ReadAsync("test", new HashSet<string> { GoogleScopes.Activity },
            start, start, default, selected: new HashSet<string> { "exercise" });
        var original = Assert.Single(result.Days);
        Assert.Contains(original.Workouts!, row => row.Id == FakeGoogle.RunId);
        store.Save(owner, store.ReadMetadata(owner)! with
        {
            HistoryDays = 730, Days = [original],
            Coverage = new Dictionary<string, SyncRange[]> { ["exercise"] = [workout], ["sleep"] = [workout] },
            WorkoutLinks = new Dictionary<string, WorkoutLinks> { [FakeGoogle.RunId] = new("https://www.strava.com/activities/987", null) },
            AndroidDays = [new(start, new() { ["readiness"] = 71 })]
        });
        var clock = new WeightClock(now.AddDays(1));
        var accounts = ActivatorUtilities.CreateInstance<HealthAccounts>(app.Services, clock);
        google.ReadHealth = (_, _) => Task.FromResult(Reply(new { }));
        await accounts.SyncAsync(owner, false, default, new(ResumeHistory: true));
        var saved = new AccountStore(app.Services.GetRequiredService<DashboardSettings>()).Read(owner)!;
        Assert.Equal(start, saved.HistoryFrom);
        Assert.Equal(731, Assert.Single(saved.Coverage!["exercise"]).Days);
        Assert.Equal(731, saved.CalendarDays(today.AddDays(1)));
        Assert.Equal(start, saved.Days[0].Date);
        Assert.Equal(start, Assert.Single(saved.AndroidDays!).Date);
        Assert.Contains(FakeGoogle.RunId, saved.WorkoutLinks!.Keys);
    }

    [Fact]
    public async Task SigningInFromAnotherBrowserDoesNotReplaceTheGrantOrInterruptAnImport()
    {
        google.IncludeActivity = google.IncludeMetrics = true;
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var account = store.ReadMetadata(owner)!;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var grant = account.Grant with { AccessToken = "earlier-access", Scopes = [.. GoogleScopes.Names.Keys] };
        store.SaveMetadata(owner, account with
        {
            Grant = grant, HistoryDays = 730,
            Coverage = new Dictionary<string, SyncRange[]>
            {
                ["sleep"] = [new(today.AddDays(-701), today)],
                ["exercise"] = [new(today.AddDays(-729), today)],
                ["electrocardiogram"] = [new(today.AddDays(-729), today)]
            }
        });
        google.SleepRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.DefaultRequestHeaders.Add("Prefer", "respond-async");
        using var response = await Send("api/sync", HttpMethod.Post, content: JsonContent.Create(new { resumeHistory = true }));
        try
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            await Send("api/logout", HttpMethod.Post);
            var redirect = await SignIn("alice");
            var current = store.ReadMetadata(owner)!;
            Assert.NotNull(current.Coverage);
            Assert.Equal(grant.AccessToken, current.Grant.AccessToken);
            Assert.Equal(grant.Scopes, current.Grant.Scopes);
            Assert.Equal("?connection=signed-in", redirect);
        }
        finally { google.SleepRelease.SetResult(); }
        await WaitForImports();
        var finished = await Dashboard();
        Assert.Equal(3 * 730, finished.GetProperty("historyProgress").GetProperty("checked").GetInt32());
        Assert.Equal(28, finished.GetProperty("syncHistory")[0].GetProperty("newChecks").GetInt32());
    }

    [Fact]
    public async Task ThreeYearResumeFinishesTheRemainingChecksWithoutRepeatingCompleteMetrics()
    {
        var today = new DateOnly(2027, 1, 1);
        var history = new SyncRange(new(2024, 1, 1), today);
        var scopes = GoogleScopes.Names.Keys.ToHashSet();
        google.ReadHealth = (_, _) => Task.FromResult(Reply(new { }));
        using var http = google.CreateClient("health");
        var reader = new GoogleHealthClient(http, isolateFailures: true);
        var metrics = (await reader.ReadAsync("test", scopes, today, today, default)).Requested;
        var daily = 0;
        var coverage = metrics.ToDictionary(type => type, type =>
        {
            var days = type switch
            {
                "exercise" or "electrocardiogram" => history.Days,
                "cardio estimate" => 3,
                _ => ++daily <= 18 ? 143 : 115
            };
            return new[] { new SyncRange(today.AddDays(1 - days), today) };
        });
        var count = coverage.Values.Sum(ranges => ranges.Single().Days);
        Assert.Equal(6266, count);
        var plan = new GoogleHistoryPlan(history, coverage, metrics);
        while (plan.Next() is { } batch)
        {
            Assert.DoesNotContain("exercise", batch.Streams);
            Assert.DoesNotContain("electrocardiogram", batch.Streams);
            var result = await reader.ReadAsync("test", scopes, batch.Range.From, batch.Range.Through,
                default, selected: batch.Streams);
            Assert.Equal(batch.Streams, result.Succeeded);
            foreach (var type in result.Succeeded)
            {
                Assert.DoesNotContain(coverage[type], range => range.From <= batch.Range.Through && range.Through >= batch.Range.From);
                coverage[type] = batch.Range.Include(coverage[type]);
            }
            count += result.Completed * batch.Range.Days;
            plan.Complete(batch.Range, batch.Streams, result);
        }
        Assert.Equal(37298, count);
        Assert.All(coverage.Values, ranges => Assert.Equal(history, Assert.Single(ranges)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task CheckpointFailureDoesNotTrapResumeOnOneBadDayOrLoseThePreviousReading(int blockedDays)
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var bad = today.AddDays(-79);
        store.Save(owner, store.ReadMetadata(owner)! with
        {
            Days = [new HealthDay(bad, SleepMinutes: 440)],
            Coverage = new Dictionary<string, SyncRange[]> { ["sleep"] = [new(today.AddDays(-33), today)] }
        });
        using var db = new SqliteConnection($"Data Source={Database};Pooling=False");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = $"""
            CREATE TRIGGER reject_day BEFORE INSERT ON account_days
            WHEN NEW.day BETWEEN {bad.DayNumber} AND {bad.DayNumber + blockedDays - 1}
            BEGIN SELECT RAISE(ABORT, 'private database message'); END;
            """;
        command.ExecuteNonQuery();
        google.ReadHealth = (_, _) => Task.FromResult(Reply(new { }));
        var first = await ResumeGoogle();
        var progress = first.GetProperty("historyProgress");
        Assert.Equal(90 - blockedDays, progress.GetProperty("checked").GetInt32());
        Assert.DoesNotContain("private database message", first.GetRawText());
        var attempt = first.GetProperty("syncHistory")[0];
        Assert.Equal(56 - blockedDays, attempt.GetProperty("newChecks").GetInt32());
        Assert.Equal(first.GetProperty("syncRuns")[0].GetProperty("id").GetGuid(), attempt.GetProperty("runId").GetGuid());
        var issue = attempt.GetProperty("issues")[0];
        Assert.Equal("sleep", issue.GetProperty("operation").GetString());
        Assert.Equal("CHECKPOINT_REJECTED", issue.GetProperty("reason").GetString());
        Assert.Equal(bad, issue.GetProperty("from").Deserialize<DateOnly>());
        Assert.Equal(440, Assert.Single(store.ReadDays(owner, bad, bad)).SleepMinutes);
        var retry = await ResumeGoogle();
        Assert.Equal(0, retry.GetProperty("syncHistory")[0].GetProperty("newChecks").GetInt32());
        Assert.Equal("failed", retry.GetProperty("syncRuns")[0].GetProperty("outcome").GetString());
        command.CommandText = "DROP TRIGGER reject_day";
        command.ExecuteNonQuery();
        var requests = new List<SyncRange>();
        google.ReadHealth = (request, _) =>
        {
            requests.Add(SleepRange(request));
            return Task.FromResult(Reply(new { }));
        };
        var repaired = await ResumeGoogle();
        Assert.Equal(new SyncRange(bad, bad.AddDays(blockedDays - 1)), Assert.Single(requests));
        Assert.Equal("complete", repaired.GetProperty("syncRuns")[0].GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task ResumeFinishesTwoUnavailableSleepTemperaturesWithoutInventingOrErasingReadings()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var history = new SyncRange(today.AddDays(-1096), today);
        var first = today.AddDays(-132);
        var second = today.AddDays(-129);
        var scopes = GoogleScopes.Names.Keys.ToHashSet();
        google.ReadHealth = (_, _) => Task.FromResult(Reply(new { }));
        using var http = google.CreateClient("health");
        var catalog = await new GoogleHealthClient(http).ReadAsync("test", scopes, today, today, default);
        var coverage = catalog.Requested.ToDictionary(type => type, _ => new[] { history });
        const string type = "daily-sleep-temperature-derivations";
        coverage[type] = [new(history.From, first.AddDays(-1)), new(first.AddDays(1), second.AddDays(-1)), new(second.AddDays(1), today)];
        var previous = store.ReadMetadata(owner)!;
        store.Save(owner, previous with
        {
            Grant = previous.Grant with { Scopes = [.. scopes] }, HistoryDays = history.Days, Coverage = coverage,
            Days = [new HealthDay(first, SleepMinutes: 400) { SkinTemperatureDelta = -.75 }, new HealthDay(second, Steps: 5000)]
        });
        Assert.Equal(37296, (await Dashboard()).GetProperty("historyProgress").GetProperty("checked").GetInt32());
        var requests = new List<DateOnly>();
        google.ReadHealth = (request, _) =>
        {
            Assert.Contains("/" + type + "/", request.RequestUri!.AbsolutePath);
            var range = SleepRange(request);
            Assert.Equal(1, range.Days);
            requests.Add(range.From);
            var date = range.From;
            var temp = date == first ? "\"NaN\"" : "33.0";
            var baseline = date == second ? "\"NaN\"" : "33.0";
            var body = $$$"""
                {"dataPoints":[{"dailySleepTemperatureDerivations":{"date":{"year":{{{date.Year}}},"month":{{{date.Month}}},"day":{{{date.Day}}}},
                  "nightlyTemperatureCelsius":{{{temp}}},"baselineTemperatureCelsius":{{{baseline}}}}}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        };
        var result = await ResumeGoogle();
        var progress = result.GetProperty("historyProgress");
        Assert.Equal(37298, progress.GetProperty("checked").GetInt32());
        Assert.Equal(34, progress.GetProperty("completeStreams").GetInt32());
        Assert.Equal("complete", result.GetProperty("syncRuns")[0].GetProperty("outcome").GetString());
        Assert.Equal(JsonValueKind.Null, result.GetProperty("syncError").ValueKind);
        Assert.Equal(2, result.GetProperty("syncHistory")[0].GetProperty("newChecks").GetInt32());
        Assert.All(result.GetProperty("days").EnumerateArray(), day => Assert.True(day.GetProperty("skinTemperatureUnavailable").GetBoolean()));
        var saved = new AccountStore(app.Services.GetRequiredService<DashboardSettings>()).Read(owner)!.Days;
        Assert.Equal(-.75, saved[0].SkinTemperatureDelta);
        Assert.Equal(400, saved[0].SleepMinutes);
        Assert.Null(saved[1].SkinTemperatureDelta);
        Assert.Equal(5000, saved[1].Steps);
        Assert.Equal([second, second, first, first], requests);
        requests.Clear();
        await ResumeGoogle();
        Assert.Empty(requests);
    }

    [Theory]
    [InlineData("\"invalid\"")]
    [InlineData("1e400")]
    public async Task ResumeKeepsAnUnserializableMeasurementOutOfTheCheckpointAndContinues(string value)
    {
        google.IncludeMetrics = true;
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var bad = today.AddDays(-73);
        const string metric = "daily-sleep-temperature-derivations";
        var recent = new SyncRange(today.AddDays(-61), today);
        store.Save(owner, store.ReadMetadata(owner)! with
        {
            Days = [new HealthDay(bad) { SkinTemperatureDelta = -.75 }],
            Coverage = new Dictionary<string, SyncRange[]> { [metric] = [recent], ["sleep"] = [recent] }
        });
        google.ReadHealth = (request, _) =>
        {
            if (!request.RequestUri!.AbsolutePath.Contains('/' + metric + '/')) return Task.FromResult(Reply(new { }));
            var range = SleepRange(request);
            if (range.From > bad || bad > range.Through) return Task.FromResult(Reply(new { }));
            var body = $$$"""
                {"dataPoints":[{"dailySleepTemperatureDerivations":{"date":{"year":{{{bad.Year}}},"month":{{{bad.Month}}},"day":{{{bad.Day}}}},
                  "nightlyTemperatureCelsius":{{{value}}},"baselineTemperatureCelsius":33}}]}
                """;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
        };
        var after = await ResumeGoogle();
        var result = after.GetProperty("syncRuns")[0];
        Assert.Equal(179, result.GetProperty("checked").GetInt32());
        var issue = Assert.Single(after.GetProperty("syncHistory")[0].GetProperty("issues").EnumerateArray());
        Assert.Equal("INVALID_RESPONSE", issue.GetProperty("reason").GetString());
        Assert.Equal(metric, issue.GetProperty("operation").GetString());
        Assert.Equal(bad, issue.GetProperty("from").Deserialize<DateOnly>());
        Assert.Equal(bad, issue.GetProperty("through").Deserialize<DateOnly>());
        Assert.Equal(-.75, Assert.Single(store.ReadDays(owner, bad, bad)).SkinTemperatureDelta);
        google.ReadHealth = (_, _) => Task.FromResult(Reply(new { }));
        var clean = await ResumeGoogle();
        Assert.Equal("complete", clean.GetProperty("syncRuns")[0].GetProperty("outcome").GetString());
        Assert.Equal(1, clean.GetProperty("syncHistory")[0].GetProperty("newChecks").GetInt32());
    }

    [Theory]
    [InlineData("NETWORK_ERROR")]
    [InlineData("READ_FAILED")]
    public async Task BrokenHistoricalReadDoesNotLoseTheBatchOrLeaveTheLastAttemptBlank(string reason)
    {
        google.IncludeActivity = google.IncludeMetrics = true;
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        google.ReadHealth = (_, _) => Task.FromResult(Reply(new { }));
        using var client = google.CreateClient("health");
        var catalog = await new GoogleHealthClient(client).ReadAsync("test-access", GoogleScopes.Standard.ToHashSet(),
            today, today, default);
        var daily = 0;
        var coverage = catalog.Requested.ToDictionary(type => type, type =>
        {
            var days = type switch
            {
                "exercise" => 730,
                "cardio estimate" => 7,
                _ => ++daily <= 18 ? 147 : 119
            };
            return new[] { new SyncRange(today.AddDays(1 - days), today) };
        });
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with { Coverage = coverage, HistoryDays = 730 });
        var before = (await Dashboard()).GetProperty("historyProgress");
        Assert.Equal(4335, before.GetProperty("checked").GetInt32());
        Assert.Equal(20440, before.GetProperty("total").GetInt32());
        var requests = 0;
        google.ReadHealth = (request, _) =>
        {
            if (Interlocked.Increment(ref requests) > 24)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
                return Task.FromResult(limited);
            }
            if (request.RequestUri!.AbsolutePath.Contains("/daily-heart-rate-zones/"))
                throw reason == "NETWORK_ERROR" ? new IOException("private upstream details")
                    : new InvalidOperationException("private upstream details");
            return Task.FromResult(Reply(new { }));
        };
        var after = await ResumeGoogle();
        var attempt = Assert.Single(after.GetProperty("syncHistory").EnumerateArray());
        Assert.Equal("partial", attempt.GetProperty("outcome").GetString());
        Assert.True(attempt.GetProperty("newChecks").GetInt32() > 0);
        var issue = Assert.Single(attempt.GetProperty("issues").EnumerateArray(),
            item => item.GetProperty("operation").GetString() == "daily-heart-rate-zones");
        Assert.Equal(reason, issue.GetProperty("reason").GetString());
        Assert.Equal(today.AddDays(-119), issue.GetProperty("through").Deserialize<DateOnly>());
        Assert.Equal(119, Assert.Single(store.ReadMetadata(owner)!.Coverage!["daily-heart-rate-zones"]).Days);
        Assert.DoesNotContain("private upstream details", after.GetRawText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExplicitImportsContinueAcrossPlannedPausesWithoutRestartingTheRecentWindow(bool resume)
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with
        {
            SyncLookbackDays = 2,
            Coverage = new Dictionary<string, SyncRange[]> { ["sleep"] = [new(today.AddDays(-2), today)] }
        });
        var requests = new List<SyncRange>();
        var clock = new HistoryClock();
        var accounts = ActivatorUtilities.CreateInstance<HealthAccounts>(app.Services, clock);
        google.ReadHealth = (request, _) =>
        {
            clock.Seconds += 200;
            requests.Add(SleepRange(request));
            return Task.FromResult(Reply(new { }));
        };
        await accounts.SyncAsync(owner, false, default, resume ? new(ResumeHistory: true) : new(HistoryFrom: today.AddDays(-89)));
        if (!resume) Assert.Equal(new SyncRange(today.AddDays(-2), today), requests.First());
        var batches = requests.Skip(resume ? 0 : 1).ToArray();
        Assert.Equal([28, 28, 28, 3], batches.Select(range => range.Days));
        Assert.Equal(today.AddDays(-3), batches[0].Through);
        Assert.Equal(today.AddDays(-89), requests[^1].From);
        var saved = store.ReadMetadata(owner)!;
        Assert.Equal(90, Assert.Single(saved.Coverage!["sleep"]).Days);
        Assert.Equal(87, saved.SyncHistory!.Sum(attempt => attempt.NewChecks));
    }

    [Fact]
    public async Task ResumeReportsAnOwnersCurrentBatchAndDoesNotMixCommands()
    {
        await SignIn("alice");
        using var conflicting = await Send("api/sync", HttpMethod.Post,
            content: JsonContent.Create(new { resumeHistory = true, recheckWorkouts = true }));
        Assert.Equal(HttpStatusCode.BadRequest, conflicting.StatusCode);
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with
        {
            Coverage = new Dictionary<string, SyncRange[]> { ["sleep"] = [new(today.AddDays(-86), today)] }
        });
        google.SleepRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.DefaultRequestHeaders.Add("Prefer", "respond-async");
        using var response = await Send("api/sync", HttpMethod.Post, content: JsonContent.Create(new { resumeHistory = true }));
        try
        {
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            var status = await (await Send("api/sync/status")).Content.ReadFromJsonAsync<JsonElement>();
            var progress = status.GetProperty("historyProgress");
            Assert.Equal(87, progress.GetProperty("checked").GetInt32());
            var batch = progress.GetProperty("current");
            Assert.Equal(today.AddDays(-89), batch.GetProperty("from").Deserialize<DateOnly>());
            Assert.Equal(today.AddDays(-87), batch.GetProperty("through").Deserialize<DateOnly>());
            Assert.Equal("sleep", Assert.Single(batch.GetProperty("streams").EnumerateArray()).GetString());
            var anonymous = await browser.GetFromJsonAsync<JsonElement>("api/sync/status");
            Assert.Equal(JsonValueKind.Null, anonymous.GetProperty("historyProgress").ValueKind);
        }
        finally { google.SleepRelease.SetResult(); }
        await WaitForImports();
        var updated = await Dashboard();
        Assert.Equal(JsonValueKind.Null, updated.GetProperty("historyProgress").GetProperty("current").ValueKind);
        Assert.Equal(3, updated.GetProperty("syncHistory")[0].GetProperty("newChecks").GetInt32());
    }

    [Fact]
    public async Task ResumeIsolatesAnInvalidDayAndOnlyRetriesThatGapNextTime()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var badDate = today.AddDays(-72);
        store.Save(owner, store.ReadMetadata(owner)! with
        {
            Days = [new(badDate, SleepMinutes: 444)],
            Coverage = new Dictionary<string, SyncRange[]> { ["sleep"] = [new(today.AddDays(-61), today)] }
        });
        var invalid = true;
        var requests = new List<SyncRange>();
        google.ReadHealth = (request, _) =>
        {
            var range = SleepRange(request);
            requests.Add(range);
            return Task.FromResult(invalid && range.From <= badDate && badDate <= range.Through
                ? Reply(new { unexpected = "private" }) : Reply(new { }));
        };
        var partial = await ResumeGoogle();
        Assert.Equal(89, partial.GetProperty("historyProgress").GetProperty("checked").GetInt32());
        Assert.Equal(444, Assert.Single(store.ReadDays(owner, badDate, badDate)).SleepMinutes);
        var issue = Assert.Single(partial.GetProperty("syncHistory")[0].GetProperty("issues").EnumerateArray());
        Assert.Equal("sleep", issue.GetProperty("operation").GetString());
        Assert.Equal(badDate, issue.GetProperty("from").Deserialize<DateOnly>());
        Assert.Equal(badDate, issue.GetProperty("through").Deserialize<DateOnly>());
        Assert.InRange(requests.Count, 2, 11);
        invalid = false;
        requests.Clear();
        var finished = await ResumeGoogle();
        Assert.Equal(new SyncRange(badDate, badDate), Assert.Single(requests));
        Assert.Equal(90, finished.GetProperty("historyProgress").GetProperty("checked").GetInt32());
        Assert.Null(finished.GetProperty("syncError").GetString());
        Assert.Null(Assert.Single(store.ReadDays(owner, badDate, badDate)).SleepMinutes);
    }

    [Fact]
    public async Task ResumeAtTwentyOnePercentMakesProgressWithoutRereadingRecentOrFinishedMetrics()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var account = store.ReadMetadata(owner)!;
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        var scopes = GoogleScopes.Names.Keys.ToHashSet();
        google.ReadHealth = (_, _) => Task.FromResult(Reply(new { }));
        using var client = google.CreateClient("health");
        var catalog = await new GoogleHealthClient(client).ReadAsync("test-access", scopes, today, today, default);
        var coverage = catalog.Requested.ToDictionary(type => type, type =>
            new[] { new SyncRange(today.AddDays(type is "exercise" or "electrocardiogram" ? -729 : -117), today) });
        store.SaveMetadata(owner, account with
        {
            Grant = account.Grant with { Scopes = [.. scopes] }, Coverage = coverage, HistoryDays = 730,
            Endurain = new(Site, "test-only-activity-access"), EndurainSync = new(Guid.NewGuid(), [])
        });
        var before = (await Dashboard()).GetProperty("historyProgress");
        Assert.Equal(21, 100 * before.GetProperty("checked").GetInt32() / before.GetProperty("total").GetInt32());
        var calls = 0;
        var reread = new System.Collections.Concurrent.ConcurrentBag<string>();
        google.ReadHealth = (request, _) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.Contains("/exercise/") || path.Contains("/electrocardiogram/")) reread.Add(path);
            if (Interlocked.Increment(ref calls) > 65)
            {
                var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                limited.Headers.RetryAfter = new(TimeSpan.FromMinutes(1));
                return Task.FromResult(limited);
            }
            if (path.Contains("/sleep/"))
            {
                var range = SleepRange(request);
                if (range.Through > today.AddDays(-118)) reread.Add("recent");
                if (range.From <= today.AddDays(-124) && range.Through >= today.AddDays(-124))
                    return Task.FromResult(Reply(new { unexpected = "private" }));
            }
            return Task.FromResult(Reply(new { }));
        };
        var after = await ResumeGoogle();
        Assert.True(after.GetProperty("historyProgress").GetProperty("checked").GetInt32() > before.GetProperty("checked").GetInt32());
        Assert.Empty(reread);
        Assert.Equal(0, google.EndurainCalls);
        var issues = after.GetProperty("syncHistory")[0].GetProperty("issues").EnumerateArray().ToArray();
        Assert.Contains(issues, issue => issue.GetProperty("reason").GetString() == "RATE_LIMIT_EXCEEDED");
        Assert.DoesNotContain("private", after.GetRawText());
    }
}
