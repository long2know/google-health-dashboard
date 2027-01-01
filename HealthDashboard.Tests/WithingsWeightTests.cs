using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;

namespace HealthDashboard.Tests;

public sealed partial class SignInTests
{
    [Fact]
    public async Task WithingsKeepsOlderMeasurementsAfterReturningToTheGoogleImportRange()
    {
        Task<HttpResponseMessage> Range(int days) => Send("api/withings/sync", HttpMethod.Post,
            content: JsonContent.Create(new { historyDays = days }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Range(365)).StatusCode);
        await SignIn("alice");
        Assert.Equal(HttpStatusCode.Conflict, (await Range(365)).StatusCode);
        google.WeighInDaysAgo = 820;
        await Dashboard(sync: true);
        Assert.EndsWith("withings-connected", (await Send(await WithingsChallenge())).Headers.Location!.OriginalString);
        await WaitForImports();
        foreach (var invalid in new[] { -1, 45, HealthAccounts.MaxDays + 1 })
            Assert.Equal(HttpStatusCode.BadRequest, (await Range(invalid)).StatusCode);
        var sleepCount = google.SleepFilters.Count;
        using var imported = await Range(1825);
        imported.EnsureSuccessStatusCode();
        await WaitForImports();
        Assert.Equal(sleepCount, google.SleepFilters.Count);
        var dashboard = await Dashboard();
        Assert.Equal(90, dashboard.GetProperty("historyDays").GetInt32());
        Assert.Equal(1825, dashboard.GetProperty("calendarDays").GetInt32());
        Assert.False(dashboard.GetProperty("withings").GetProperty("followsGoogle").GetBoolean());
        Assert.Equal(1825, dashboard.GetProperty("withings").GetProperty("checkedDays").GetInt32());
        var first = dashboard.GetProperty("days")[0];
        Assert.Equal(dashboard.GetProperty("today").Deserialize<DateOnly>().AddDays(-820), first.GetProperty("date").Deserialize<DateOnly>());
        Assert.Equal(74.18, first.GetProperty("withings")[0].GetProperty("weightKg").GetDouble(), 2);
        Assert.Equal(JsonValueKind.Null, first.GetProperty("sleepMinutes").ValueKind);
        var refreshed = await Dashboard(sync: true);
        Assert.Equal(first.GetRawText(), refreshed.GetProperty("days")[0].GetRawText());
        using var follow = await Range(0);
        follow.EnsureSuccessStatusCode();
        await WaitForImports();
        var retained = await Dashboard();
        Assert.True(retained.GetProperty("withings").GetProperty("followsGoogle").GetBoolean());
        Assert.Equal(90, retained.GetProperty("withings").GetProperty("historyDays").GetInt32());
        Assert.Equal(821, retained.GetProperty("calendarDays").GetInt32());
        Assert.Equal(first.GetRawText(), retained.GetProperty("days")[0].GetRawText());
        Assert.Contains(retained.GetProperty("days").EnumerateArray(), day => day.GetProperty("sleepMinutes").ToString() == "412");
        var store = new AccountStore(app.Services.GetRequiredService<DashboardSettings>());
        Assert.Single(store.Read(Assert.Single(store.Owners()))!.Days, day => day.Withings != null);
        using var manual = await Send("api/android-readings", HttpMethod.Post, content: JsonContent.Create(
            new AndroidReadings(first.GetProperty("date").Deserialize<DateOnly>(), new() { ["sleepScore"] = 80 })));
        Assert.Equal(HttpStatusCode.NoContent, manual.StatusCode);
    }

    [Fact]
    public async Task ChangingWithingsRangeKeepsAPhoneScoreEnteredOnAnOlderScaleDate()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = (await Dashboard()).GetProperty("today").Deserialize<DateOnly>();
        var older = today.AddDays(-180);
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with
        {
            Withings = new(new("access", "refresh", DateTimeOffset.UtcNow.AddHours(2), "123"), [], HistoryDays: 365)
        });
        using var saved = await Send("api/android-readings", HttpMethod.Post, content:
            JsonContent.Create(new AndroidReadings(older, new() { ["heartAge"] = 45 })));
        Assert.Equal(HttpStatusCode.NoContent, saved.StatusCode);
        using var reset = await Send("api/withings/sync", HttpMethod.Post, content: JsonContent.Create(new { historyDays = 0 }));
        reset.EnsureSuccessStatusCode();
        await WaitForImports();
        var view = await Dashboard(sync: true);
        Assert.Equal(90, view.GetProperty("withings").GetProperty("historyDays").GetInt32());
        Assert.Equal(365, view.GetProperty("calendarDays").GetInt32());
        Assert.Equal(older, Assert.Single(view.GetProperty("androidDays").EnumerateArray()).GetProperty("date").Deserialize<DateOnly>());
        using var cleared = await Send("api/android-readings", HttpMethod.Post, content:
            JsonContent.Create(new AndroidReadings(older, [])));
        Assert.Equal(HttpStatusCode.NoContent, cleared.StatusCode);
        Assert.Equal(90, (await Dashboard()).GetProperty("calendarDays").GetInt32());
    }

    [Fact]
    public async Task CoreAccessStillImportsWeightAndAnUpgradeRechecksEarlierMeasurements()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var at = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var oldest = DateOnly.FromDateTime(at.UtcDateTime);
        var now = at.AddDays(89);
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with
        {
            Withings = new(new("access", "refresh", now.AddHours(1), "123"), [])
        });
        using var feed = new WeightFeed(oldest) { FailOldest = false, RestrictTypes = true };
        var accounts = ActivatorUtilities.CreateInstance<HealthAccounts>(app.Services, feed, new WeightClock(now));
        await accounts.SyncWithingsAsync(owner, false, default);
        var basic = store.Read(owner)!;
        Assert.True(basic.Withings!.CoreOnly);
        Assert.False(basic.Withings.ReconnectRequired);
        Assert.Null(basic.Withings.Error);
        Assert.Equal(71.25, Assert.Single(basic.Days).Withings![0].WeightKg);

        feed.Starts.Clear();
        feed.RestrictTypes = false;
        await accounts.SyncWithingsAsync(owner, false, default);
        Assert.Equal([oldest.AddDays(82), oldest], feed.Starts);
        Assert.False(store.ReadMetadata(owner)!.Withings!.CoreOnly);
    }

    [Fact]
    public async Task WithingsUpgradeBackfillsWeightsOnceAndResumesAfterAFailedWindow()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var at = DateTimeOffset.FromUnixTimeSeconds(1700000000);
        var oldest = DateOnly.FromDateTime(at.UtcDateTime);
        var now = at.AddDays(119);
        var today = oldest.AddDays(119);
        var grant = new WithingsGrant("test-access", "test-refresh", now.AddHours(1), "123");
        var previous = new WithingsReading(at, 118, 71, null, null);
        store.Save(owner, store.ReadMetadata(owner)! with
        {
            HistoryDays = 120,
            Withings = new WithingsConnection(grant, [new(oldest, today)], LastSyncedAt: now.AddDays(-1)),
            Days = [new HealthDay(oldest) { WeightKg = 74, Withings = [previous] }]
        });
        using var feed = new WeightFeed(oldest);
        var accounts = ActivatorUtilities.CreateInstance<HealthAccounts>(app.Services, feed, new WeightClock(now));
        await accounts.SyncWithingsAsync(owner, false, default);
        var interrupted = store.Read(owner)!;
        Assert.NotNull(interrupted.Withings!.Error);
        Assert.Equal(previous, Assert.Single(Assert.Single(interrupted.Days).Withings!));
        Assert.Equal([today.AddDays(-7), today.AddDays(-97), oldest], feed.Starts);

        feed.FailOldest = false;
        feed.Starts.Clear();
        await accounts.SyncWithingsAsync(owner, false, default);
        Assert.Equal([today.AddDays(-7), oldest], feed.Starts);
        var recovered = store.Read(owner)!;
        Assert.Null(recovered.Withings!.Error);
        Assert.Equal(grant, recovered.Withings.Grant);
        var day = Assert.Single(recovered.Days);
        Assert.Equal(74, day.WeightKg);
        Assert.Equal([previous with { WeightKg = 71.25 },
            new WithingsReading(at.AddMinutes(1), null, null, null, null, 72)], day.Withings!);

        feed.Starts.Clear();
        await accounts.SyncWithingsAsync(owner, false, default);
        Assert.Equal(today.AddDays(-7), Assert.Single(feed.Starts));

        feed.Starts.Clear();
        await accounts.SaveSyncLookbackAsync(owner, 2, default);
        await accounts.SyncWithingsAsync(owner, false, default);
        Assert.Equal(today.AddDays(-2), Assert.Single(feed.Starts));
        Assert.Equal(day.Withings, store.Read(owner)!.Days[0].Withings);
    }

    private sealed class WeightClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private sealed class WeightFeed(DateOnly oldest) : HttpMessageHandler, IHttpClientFactory
    {
        internal List<DateOnly> Starts { get; } = [];
        internal bool FailOldest { get; set; } = true;
        internal bool RestrictTypes { get; set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false)
        {
            BaseAddress = new("https://wbsapi.withings.net/")
        };

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("/measure", request.RequestUri!.AbsolutePath);
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            if (RestrictTypes && form["meastypes"].ToString().Split(',').Contains("91"))
                return new(HttpStatusCode.Forbidden);
            var first = DateTimeOffset.FromUnixTimeSeconds(long.Parse(form["startdate"].ToString()));
            Starts.Add(DateOnly.FromDateTime(first.UtcDateTime));
            if (FailOldest && Starts[^1] == oldest) return new(HttpStatusCode.ServiceUnavailable);
            return new(HttpStatusCode.OK) { Content = new StringContent("""
                {"status":0,"body":{"measuregrps":[
                  {"grpid":2,"date":1700000060,"measures":[{"type":1,"value":72,"unit":0}]},
                  {"grpid":1,"date":1700000000,"measures":[{"type":1,"value":71250,"unit":-3},
                    {"type":10,"value":118,"unit":0},{"type":9,"value":71,"unit":0}]}]}}
                """) };
        }
    }
}
