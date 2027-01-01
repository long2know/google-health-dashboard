using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;

namespace HealthDashboard.Tests;

public sealed partial class SignInTests
{
    private const string StravaId = "9007199254740993";

    private Task<HttpResponseMessage> Providers(string workouts, string primary = "google") =>
        Send("api/providers", HttpMethod.Post, content: JsonContent.Create(new { primary, workouts }));

    private static object StravaRun(string title = "Private tempo", string id = StravaId) => new
    {
        stravaId = id, title, type = "Run", start = DateTime.UtcNow.Date.AddDays(-1).AddHours(8),
        distance = 3017, duration = 900, description = "private notes"
    };

    private Task<HttpResponseMessage> Upload(params object[] rows) =>
        Send("api/strava/import", HttpMethod.Post, content: JsonContent.Create(rows));

    [Fact]
    public async Task SparseRedeliveryRetainsCsvMeasurementsAndUsesTheOwnersLocalDay()
    {
        await SignIn("alice", "America/Los_Angeles");
        await Providers("strava");
        const string id = "123456789012345678901234";
        var csv = "Activity ID,Activity Date,Activity Name,Activity Type,Distance,Distance,Max Heart Rate,Calories,Activity Description\r\n" +
            $"{id},\"Jan 2, 2025, 6:30:00 AM\",Walk,Walk,3,3000,165,225," + new string('x', 10000);
        using var response = await Send("api/strava/import", HttpMethod.Post, content: new StringContent(csv, Encoding.UTF8, "text/csv"));
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        var update = new { stravaId = id, title = "Evening walk", type = "Walk", start = "2025-01-02T06:30:00Z", distance = 3100 };
        Assert.Equal(HttpStatusCode.NoContent, (await Upload(update)).StatusCode);
        var day = Assert.Single((await Dashboard()).GetProperty("days").EnumerateArray());
        Assert.Equal("2025-01-01", day.GetProperty("date").GetString());
        var workout = Assert.Single(day.GetProperty("workouts").EnumerateArray());
        Assert.Equal("strava:" + id, workout.GetProperty("id").GetString());
        Assert.Equal(22 * 60 + 30, workout.GetProperty("startMinute").GetInt32());
        Assert.Equal(3100, workout.GetProperty("distanceMeters").GetInt32());
        Assert.Equal(165, workout.GetProperty("maxBpm").GetInt32());
        Assert.Equal(225, workout.GetProperty("calories").GetInt32());
        Assert.Equal("Evening walk", workout.GetProperty("stravaName").GetString());
    }

    [Fact]
    public async Task AgentAutomationDeliveriesAreWriteOnlyRetryableAndRevocable()
    {
        async Task<string> Issue()
        {
            using var response = await Send("api/strava/key", HttpMethod.Post);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl!.NoStore);
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("token").GetString()!;
        }
        async Task<HttpStatusCode> Deliver(string key, object? payload = null)
        {
            using var request = new HttpRequestMessage(payload == null ? HttpMethod.Head : HttpMethod.Post, "api/strava/inbox");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            if (payload != null) request.Content = JsonContent.Create(payload);
            using var response = await browser.SendAsync(request);
            Assert.DoesNotContain(StravaId, await response.Content.ReadAsStringAsync());
            return response.StatusCode;
        }
        await SignIn("alice");
        await Providers("strava");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/strava/inbox", HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, await Deliver("invalid"));
        var old = await Issue();
        Assert.Equal(HttpStatusCode.NoContent, await Deliver(old));
        var token = await Issue();
        Assert.Equal(HttpStatusCode.Unauthorized, await Deliver(old));
        var before = await Dashboard();
        var batch = new { message = JsonSerializer.Serialize(new[] { StravaRun() }) };
        Assert.Equal(HttpStatusCode.NoContent, await Deliver(token, batch));
        Assert.Equal(HttpStatusCode.NoContent, await Deliver(token, batch));
        Assert.Equal(HttpStatusCode.BadRequest, await Deliver(token, new { message = "[{" }));
        var incoming = await Dashboard();
        Assert.Equal(1, incoming.GetProperty("strava").GetProperty("imported").GetInt32());
        Assert.DoesNotContain(token, incoming.GetRawText());
        var status = await (await Send("api/sync/status?brief=true")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(before.GetProperty("providerRevision").GetGuid(), status.GetProperty("providerRevision").GetGuid());
        Assert.Equal(incoming.GetProperty("providerRevision").GetGuid(), status.GetProperty("providerRevision").GetGuid());
        await Send("api/strava/revoke", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Unauthorized, await Deliver(token, batch));
        token = await Issue();
        await Providers("none");
        await Providers("strava");
        Assert.Equal(HttpStatusCode.Unauthorized, await Deliver(token, batch));
        Assert.Contains(StravaId, (await Dashboard()).GetRawText());
        token = await Issue();
        await Send("api/strava/clear", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Unauthorized, await Deliver(token, batch));
        Assert.DoesNotContain(StravaId, (await Dashboard()).GetRawText());
    }

    [Fact]
    public async Task ASourceSwitchWaitsForTheCurrentEndurainJobWithoutDiscardingItsResults()
    {
        await SignIn("alice");
        await ConnectEndurain();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        google.ReadEndurain = async (request, ct) =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/activities")) return ActivityPage();
            started.TrySetResult();
            await release.Task.WaitAsync(ct);
            return Changes("next", false, (SecondId, 3));
        };
        var worker = app.Services.GetRequiredService<SyncWorker>();
        var owner = Assert.Single(app.Services.GetRequiredService<AccountStore>().Owners());
        var sync = worker.StartEndurainAsync(owner);
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.Equal(HttpStatusCode.Conflict, (await Providers("strava")).StatusCode);
        }
        finally { release.TrySetResult(); }
        await sync;
        Assert.Contains(SecondId, (await Dashboard()).GetRawText());
        Assert.Equal(HttpStatusCode.NoContent, (await Providers("strava")).StatusCode);
        Assert.DoesNotContain(SecondId, (await Dashboard()).GetRawText());
    }

    [Fact]
    public async Task ProviderSelectionPreservesButPausesEndurainAndRejectsUnavailableHealthProviders()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await Providers("strava")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Upload(StravaRun())).StatusCode);
        await SignIn("alice");
        await ConnectEndurain();
        var view = await Dashboard();
        Assert.Equal("endurain", view.GetProperty("workoutProvider").GetString());
        Assert.Equal("google", Assert.Single(view.GetProperty("primaryProviders").EnumerateArray(),
            item => item.GetProperty("available").GetBoolean()).GetProperty("id").GetString());
        foreach (var unavailable in new[] { "oura", "apple", "samsung", "strava" })
            Assert.Equal(HttpStatusCode.BadRequest, (await Providers("none", unavailable)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Providers("unknown")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Upload(StravaRun())).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Providers("strava")).StatusCode);
        var calls = google.EndurainCalls;
        Assert.Equal(HttpStatusCode.Conflict, (await Send("api/endurain/sync", HttpMethod.Post)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Upload(StravaRun())).StatusCode);
        var imported = await Dashboard(sync: true);
        Assert.Equal(calls, google.EndurainCalls);
        Assert.Equal("strava", imported.GetProperty("workoutProvider").GetString());
        Assert.Equal(1, imported.GetProperty("strava").GetProperty("imported").GetInt32());
        Assert.DoesNotContain(ImportedId, imported.GetRawText());
        Assert.Contains("strava:" + StravaId, imported.GetRawText());
        await Providers("none");
        var onlyGoogle = (await Dashboard()).GetRawText();
        Assert.DoesNotContain(ImportedId, onlyGoogle);
        Assert.DoesNotContain(StravaId, onlyGoogle);
        await Providers("endurain");
        var restored = (await Dashboard()).GetRawText();
        Assert.Contains(ImportedId, restored);
        Assert.DoesNotContain(StravaId, restored);
        await Providers("strava");
        Assert.Contains(StravaId, (await Dashboard()).GetRawText());
    }

    [Fact]
    public async Task ImportsAreAtomicOwnerScopedAndUpdateMatchingWorkoutsWithoutDuplicatingGoogle()
    {
        google.IncludeActivity = true;
        await SignIn("alice");
        var before = await Dashboard(sync: true);
        await Providers("strava");
        var run = StravaRun();
        Assert.Equal(HttpStatusCode.NoContent, (await Upload(run, run)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Upload(StravaRun("Edited run"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(StravaRun("Discard"), StravaRun("Bad", "abc"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Upload(StravaRun("Conflicting"), run)).StatusCode);
        var view = await Dashboard();
        var status = view.GetProperty("strava");
        Assert.Equal(1, status.GetProperty("matched").GetInt32());
        Assert.Equal(1, status.GetProperty("imported").GetInt32());
        var day = Assert.Single(view.GetProperty("days").EnumerateArray(), d => d.GetProperty("workoutCount").ValueKind == JsonValueKind.Number);
        Assert.Equal(2, day.GetProperty("workoutCount").GetInt32());
        Assert.Equal(3017, day.GetProperty("workoutDistanceMeters").GetInt32());
        Assert.Equal(JsonValueKind.Null, day.GetProperty("distanceMeters").ValueKind);
        var matched = Assert.Single(day.GetProperty("workouts").EnumerateArray(), w => w.GetProperty("isRun").GetBoolean());
        Assert.Equal(FakeGoogle.RunId, matched.GetProperty("id").GetString());
        Assert.Equal("google-strava", matched.GetProperty("source").GetString());
        Assert.Equal("Edited run", matched.GetProperty("stravaName").GetString());
        Assert.DoesNotContain("private notes", view.GetRawText());
        Assert.Equal(before.GetProperty("syncHistory").GetRawText(), view.GetProperty("syncHistory").GetRawText());
        var store = app.Services.GetRequiredService<AccountStore>();
        Assert.DoesNotContain(StravaId, JsonSerializer.Serialize(store.Read(Assert.Single(store.Owners()))));
        var disk = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Database));
        Assert.DoesNotContain(StravaId, disk);
        Assert.DoesNotContain("Edited run", disk);
        async Task<int> Pair(WorkoutLinks links)
        {
            var result = await Send("api/workouts/links", HttpMethod.Post, content: JsonContent.Create(new { id = FakeGoogle.RunId, links }));
            result.EnsureSuccessStatusCode();
            return (await Dashboard()).GetProperty("strava").GetProperty("matched").GetInt32();
        }
        Assert.Equal(0, await Pair(new(null, null, Separate: true)));
        Assert.Equal(1, await Pair(new("https://www.strava.com/activities/" + StravaId, null)));
        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        Assert.Equal("none", (await Dashboard()).GetProperty("workoutProvider").GetString());
        await Providers("strava");
        Assert.DoesNotContain(StravaId, (await Dashboard()).GetRawText());
        await Send("api/logout", HttpMethod.Post);
        await SignIn("alice");
        Assert.Contains("Edited run", (await Dashboard()).GetRawText());
        Assert.Equal(HttpStatusCode.NoContent, (await Send("api/strava/clear", HttpMethod.Post)).StatusCode);
        var cleared = await Dashboard();
        Assert.DoesNotContain("Edited run", cleared.GetRawText());
        Assert.Contains(FakeGoogle.RunId, cleared.GetRawText());
        Assert.Contains(StravaId, cleared.GetProperty("workoutLinks").GetRawText());
    }
}
