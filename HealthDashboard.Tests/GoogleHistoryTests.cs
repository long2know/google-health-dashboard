using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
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
    public async Task OneResumeContinuesAcrossPlannedPausesWithoutRestartingTheRecentWindow()
    {
        await SignIn("alice");
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        store.SaveMetadata(owner, store.ReadMetadata(owner)! with
        {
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
        await accounts.SyncAsync(owner, false, default, new(ResumeHistory: true));
        Assert.Equal([28, 28, 28, 3], requests.Select(range => range.Days));
        Assert.Equal(today.AddDays(-3), requests[0].Through);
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
