using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace GoogleHealthDashboard.Tests;

public sealed class SignInTests : IAsyncLifetime
{
    private const string Origin = "https://apps.long2know.com";
    private const string Base = Origin + "/google-health-dashboard/";
    private const string Callback = Base + "oauth/google/callback";
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dashboard-tests-");
    private readonly FakeGoogle google = new();
    private readonly CookieContainer cookies = new();
    private WebApplication app = null!;
    private HttpClient browser = null!;
    private string Database => Path.Combine(directory.FullName, "health.sqlite");

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var config = builder.Configuration.GetSection("GoogleHealthDashboard");
        config["Google:ClientId"] = "test-client";
        config["Google:ClientSecret"] = "test-only";
        config["Google:AllowedEmails"] = "Alice@example.test, bob@example.test";
        config["EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        config["SyncMinutes"] = "0";
        config["SqlitePath"] = Database;
        builder.Services.AddSingleton<IHttpClientFactory>(google);
        builder.Services.PostConfigure<OpenIdConnectOptions>(GoogleSignIn.Scheme, google.Configure);
        app = Program.Build(builder, new DashboardSettings(builder.Configuration));
        await app.StartAsync();
        browser = app.GetTestClient();
        browser.BaseAddress = new Uri(Base);
    }

    [Fact]
    public async Task AuthenticatesWithReadOnlyConsentAndKeepsAccountsAndTokensPrivate()
    {
        Assert.Equal("?connection=connected", await SignIn("alice"));
        var alice = await Dashboard(sync: true);
        Assert.True(alice.GetProperty("signedIn").GetBoolean());
        Assert.Equal("alice@example.test", alice.GetProperty("userName").GetString());
        Assert.Equal("sleep", Assert.Single(alice.GetProperty("grants").EnumerateArray()).GetString());
        Assert.Contains(alice.GetProperty("days").EnumerateArray(), d => d.GetProperty("sleepMinutes").ToString() == "412");
        var disk = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Database));
        Assert.DoesNotContain("private-refresh", disk);
        Assert.DoesNotContain("alice@example.test", disk);
        Assert.DoesNotContain("SleepMinutes", disk);

        google.Unavailable = true;
        var stale = await Dashboard(sync: true);
        Assert.Equal(alice.GetProperty("days").ToString(), stale.GetProperty("days").ToString());
        Assert.NotEmpty(stale.GetProperty("syncError").GetString()!);
        Assert.NotEmpty(stale.GetProperty("syncHistory").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await Send("api/logout", HttpMethod.Post)).StatusCode);
        var anonymous = await Dashboard();
        Assert.False(anonymous.GetProperty("signedIn").GetBoolean());
        Assert.Empty(anonymous.GetProperty("days").EnumerateArray());
        Assert.Empty(anonymous.GetProperty("syncHistory").EnumerateArray());
        Assert.Null(anonymous.GetProperty("syncError").GetString());

        Assert.Equal("?connection=connected", await SignIn("bob"));
        var bob = await Dashboard();
        Assert.Empty(bob.GetProperty("days").EnumerateArray());
        Assert.Empty(bob.GetProperty("syncHistory").EnumerateArray());
        Assert.Null(bob.GetProperty("syncError").GetString());
        Assert.Equal(HttpStatusCode.OK, (await Send("api/google/disconnect", HttpMethod.Post)).StatusCode);
        Assert.True(google.Revoked);
        Assert.Single(app.Services.GetRequiredService<AccountStore>().Owners());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/sync", HttpMethod.Post)).StatusCode);
    }

    [Theory]
    [InlineData("SERVICE_DISABLED", "enable-api")]
    [InlineData("ACCOUNT_NOT_LINKED", "link-account")]
    public async Task DeniedReadCanBeRetriedWithoutSigningInAgainAndStaysInHistory(string reason, string action)
    {
        var denial = ("sleep", reason);
        google.Denied = denial;
        Assert.Equal("?connection=connected", await SignIn("alice"));
        var denied = await Dashboard(sync: true);
        Assert.True(denied.GetProperty("signedIn").GetBoolean());
        if (reason == "ACCOUNT_NOT_LINKED")
            Assert.False(denied.GetProperty("connected").GetBoolean());
        Assert.False(denied.GetProperty("reconnectRequired").GetBoolean());
        Assert.Equal(action, denied.GetProperty("syncAction").GetString());
        Assert.NotEmpty(denied.GetProperty("syncError").GetString()!);
        Assert.Null(denied.GetProperty("lastSyncedAt").GetString());
        Assert.Empty(denied.GetProperty("days").EnumerateArray());
        AssertHistory(denied, denial, "failed");

        // The test client sends no session cookie unless Send adds it.
        var anonymous = await browser.GetFromJsonAsync<JsonElement>("api/dashboard");
        Assert.False(anonymous.GetProperty("signedIn").GetBoolean());
        Assert.Null(anonymous.GetProperty("syncAction").GetString());
        Assert.Null(anonymous.GetProperty("syncError").GetString());
        Assert.Empty(anonymous.GetProperty("syncHistory").EnumerateArray());

        google.Denied = null;
        var recovered = await Dashboard(sync: true);
        Assert.True(recovered.GetProperty("connected").GetBoolean());
        Assert.Null(recovered.GetProperty("syncAction").GetString());
        Assert.Null(recovered.GetProperty("syncError").GetString());
        Assert.Contains(recovered.GetProperty("days").EnumerateArray(), d => d.GetProperty("sleepMinutes").ToString() == "412");
        Assert.Equal(0, google.RefreshCount);
        AssertHistory(await Dashboard(), denial, "success", "failed");
    }

    [Fact]
    public async Task DeniedMetricKeepsItsPriorValueWhileOtherMetricsAdvanceUntilFullRecovery()
    {
        google.IncludeMetrics = true;
        Assert.Equal("?connection=connected", await SignIn("alice"));
        var first = await Dashboard(sync: true);
        var lastFull = first.GetProperty("lastSyncedAt").GetDateTimeOffset();
        AssertMeasurements(first, sleep: 412, bpm: 62, hrv: 38);

        var denial = ("daily-resting-heart-rate", "DATA_ACCESS_DENIED");
        google.Change = 1;
        google.Denied = denial;
        var partial = await Dashboard(sync: true);
        Assert.True(partial.GetProperty("partialSync").GetBoolean());
        Assert.NotEmpty(partial.GetProperty("syncError").GetString()!);
        Assert.Equal(lastFull, partial.GetProperty("lastSyncedAt").GetDateTimeOffset());
        AssertMeasurements(partial, sleep: 413, bpm: 62, hrv: 39);
        AssertHistory(partial, denial, "partial", "success");

        google.Denied = null;
        var recovered = await Dashboard(sync: true);
        Assert.False(recovered.GetProperty("partialSync").GetBoolean());
        Assert.Null(recovered.GetProperty("syncError").GetString());
        Assert.True(recovered.GetProperty("lastSyncedAt").GetDateTimeOffset() > lastFull);
        AssertMeasurements(recovered, sleep: 413, bpm: 63, hrv: 39);
        AssertHistory(recovered, denial, "success", "partial", "success");

        static void AssertMeasurements(JsonElement view, int sleep, int bpm, int hrv)
        {
            var day = Assert.Single(view.GetProperty("days").EnumerateArray(),
                d => d.GetProperty("sleepMinutes").ValueKind == JsonValueKind.Number);
            Assert.Equal(sleep, day.GetProperty("sleepMinutes").GetInt32());
            Assert.Equal(bpm, day.GetProperty("restingBpm").GetInt32());
            Assert.Equal(hrv, day.GetProperty("hrvMs").GetInt32());
        }
    }

    [Theory]
    [InlineData("outsider", true)]
    [InlineData("alice", false)]
    public async Task RequiresAllowedVerifiedEmail(string account, bool verified)
    {
        google.Verified = verified;
        Assert.Equal("?connection=forbidden", await SignIn(account));
        Assert.Empty(app.Services.GetRequiredService<AccountStore>().Owners());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/sync", HttpMethod.Post)).StatusCode);
    }

    [Fact]
    public async Task WildcardAdmitsOtherVerifiedUsersButBlankAccessDisablesSignIn()
    {
        var settings = app.Services.GetRequiredService<DashboardSettings>();
        settings.AllowedEmails.Clear();
        var challenge = await Send("api/google/connect", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, challenge.StatusCode);
        settings.AllowedEmails.Add("*");
        Assert.Equal("?connection=connected", await SignIn("anyone"));
        var dashboard = await (await Send("api/dashboard")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("anyone@example.test", dashboard.GetProperty("userName").GetString());
        settings.AllowedEmails.Remove("*");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/sync", HttpMethod.Post)).StatusCode);
    }

    [Fact]
    public async Task RotatedRefreshTokenSurvivesRestartAndRevokedAccessStopsBackgroundSync()
    {
        google.ShortLived = true;
        Assert.Equal("?connection=connected", await SignIn("alice"));
        var accountStore = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(accountStore.Owners());
        var first = await (await Send("api/sync", HttpMethod.Post)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(first.GetProperty("reconnectRequired").GetBoolean());
        Assert.Equal(1, google.RefreshCount);
        var reopened = new AccountStore(app.Services.GetRequiredService<DashboardSettings>());
        var saved = reopened.Read(owner)!;
        Assert.Equal("rotated", saved.Grant.RefreshToken);
        reopened.Save(owner, saved with { Grant = saved.Grant with { ExpiresAt = DateTimeOffset.UnixEpoch } });
        var denied = await (await Send("api/sync", HttpMethod.Post)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(denied.GetProperty("reconnectRequired").GetBoolean());
        var failure = Assert.Single(denied.GetProperty("syncHistory")[0].GetProperty("issues").EnumerateArray());
        Assert.Equal("token refresh", failure.GetProperty("operation").GetString());
        Assert.Equal(400, failure.GetProperty("status").GetInt32());
        Assert.Equal("RECONNECT_REQUIRED", failure.GetProperty("reason").GetString());
        Assert.Equal(first.GetProperty("days").ToString(), denied.GetProperty("days").ToString());
        await Send("api/sync", HttpMethod.Post);
        Assert.Equal(2, google.RefreshCount);
    }

    [Fact]
    public async Task RefreshTimeoutRetriesWithoutLosingTheRotatedGrantOrForcingANinetyDayRecovery()
    {
        google.ShortLived = true;
        google.RefreshTimeouts = 1;
        await SignIn("alice");
        var first = await Dashboard(sync: true);
        Assert.Equal(2, google.RefreshCount);
        Assert.Equal(1, first.GetProperty("syncHistory")[0].GetProperty("retries").GetInt32());
        Assert.Equal(90, first.GetProperty("syncHistory")[0].GetProperty("windowDays").GetInt32());
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var current = store.Read(owner)!;
        Assert.Equal("rotated", current.Grant.RefreshToken);
        var oldest = current.Days[0] with { SleepMinutes = 433 };
        store.Save(owner, current with
        {
            Days = [oldest, .. current.Days.Skip(1)], LastAttempt = DateTimeOffset.UtcNow.AddHours(-2),
            SyncError = "A previous token refresh timed out."
        });
        using var config = new ConfigurationManager { ["GoogleHealthDashboard:Google:AllowedEmails"] = current.Email };
        var accounts = new HealthAccounts(store, app.Services.GetRequiredService<GoogleTokens>(), google,
            new DashboardSettings(config), TimeProvider.System, app.Services.GetRequiredService<ILogger<HealthAccounts>>());
        await accounts.SyncAsync(owner, scheduled: true, CancellationToken.None);
        var recovered = store.Read(owner)!;
        Assert.Equal(7, recovered.SyncHistory![0].WindowDays);
        Assert.Equal("success", recovered.SyncHistory[0].Outcome);
        Assert.Contains(DateTime.UtcNow.AddDays(-6).ToString("yyyy-MM-dd"), google.SleepFilter);
        Assert.Equal(433, recovered.Days[0].SleepMinutes);
        Assert.Equal(90, recovered.Days.Count);
        Assert.Null(recovered.SyncError);
    }

    [Fact]
    public async Task TimedOutSleepStreamKeepsItsOldValueAndOtherMetricsAdvance()
    {
        google.IncludeMetrics = true;
        await SignIn("alice");
        var before = await Dashboard(sync: true);
        google.Change = 1;
        google.SleepTimeouts = 2;
        var after = await Dashboard(sync: true);
        Assert.True(after.GetProperty("partialSync").GetBoolean());
        Assert.Equal(before.GetProperty("lastSyncedAt").ToString(), after.GetProperty("lastSyncedAt").ToString());
        var day = after.GetProperty("days").EnumerateArray().Single(d => d.GetProperty("sleepMinutes").ValueKind == JsonValueKind.Number);
        Assert.Equal(412, day.GetProperty("sleepMinutes").GetInt32());
        Assert.Equal(63, day.GetProperty("restingBpm").GetInt32());
        var attempt = after.GetProperty("syncHistory")[0];
        Assert.Equal(1, attempt.GetProperty("retries").GetInt32());
        var issue = Assert.Single(attempt.GetProperty("issues").EnumerateArray());
        Assert.Equal("sleep", issue.GetProperty("operation").GetString());
        Assert.Equal("TIMEOUT", issue.GetProperty("reason").GetString());
        Assert.Equal(JsonValueKind.Null, issue.GetProperty("status").ValueKind);
        Assert.DoesNotContain("private", after.GetProperty("syncError").GetString()!);
        Assert.False((await Dashboard(sync: true)).GetProperty("partialSync").GetBoolean());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AsyncSyncIsJoinedAndCannotOverwriteEditsOrRecreateADisconnectedAccount(bool disconnect)
    {
        await SignIn("alice");
        google.SleepRelease = new(TaskCreationOptions.RunContinuationsAsynchronously);
        browser.DefaultRequestHeaders.Add("Prefer", "respond-async");
        using var response = await Send("api/sync", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.True((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("syncRunning").GetBoolean());
        var worker = app.Services.GetRequiredService<SyncWorker>();
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var pending = worker.StartSyncAsync(owner);
        try
        {
            Assert.True((await Dashboard()).GetProperty("syncRunning").GetBoolean());
            Assert.Equal(HttpStatusCode.Accepted, (await Send("api/sync", HttpMethod.Post)).StatusCode);
            Assert.False((await browser.GetFromJsonAsync<JsonElement>("api/sync/status")).GetProperty("syncRunning").GetBoolean());
            var status = await Send("api/sync/status");
            Assert.True((await status.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("syncRunning").GetBoolean());
            if (disconnect)
                Assert.Equal(HttpStatusCode.OK, (await Send("api/google/disconnect", HttpMethod.Post).WaitAsync(TimeSpan.FromSeconds(3))).StatusCode);
            else
            {
                var layout = new DashboardLayout(new(), "mainSleepMinutes", 445, 9, 17, 475, null, null);
                Assert.Equal(HttpStatusCode.NoContent, (await Send("api/layout", HttpMethod.Post,
                    content: JsonContent.Create(layout)).WaitAsync(TimeSpan.FromSeconds(3))).StatusCode);
            }
        }
        finally { google.SleepRelease.SetResult(); }
        await pending.WaitAsync(TimeSpan.FromSeconds(3));
        Assert.False(worker.IsRunning(owner));
        Assert.Equal(1, google.SleepRequests);
        if (disconnect) Assert.Null(store.Read(owner));
        else
        {
            var saved = store.Read(owner)!;
            Assert.Single(saved.SyncHistory!);
            Assert.Equal(475, saved.Layout!.SleepTarget);
            Assert.Contains(saved.Days, day => day.SleepMinutes == 412);
        }
    }

    [Fact]
    public async Task RejectsUnsolicitedCallbacksAndCrossOriginRequests()
    {
        var callback = await Send("oauth/google/callback?code=sample&state=not-issued");
        Assert.Equal("/google-health-dashboard/?connection=failed", callback.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("api/google/connect", HttpMethod.Post, "https://other.example")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send("/api/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send("/google-health-dashboard-other/api/dashboard")).StatusCode);
        Assert.Empty(app.Services.GetRequiredService<AccountStore>().Owners());
    }

    [Fact]
    public async Task OptionalPermissionsAreExplicitAndCannotRequestArbitraryGoogleScopes()
    {
        using var form = new FormUrlEncodedContent([
            new("timeZone", "UTC"), new("category", "nutrition"), new("category", "ecg"), new("category", "location"),
            new("category", "nutrition"), new("category", "https://www.googleapis.com/auth/cloud-platform")
        ]);
        using var challenge = await Send("api/google/connect", HttpMethod.Post, content: form);
        var scopes = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query)["scope"].ToString().Split(' ');
        Assert.Equal(8, scopes.Length);
        Assert.All(GoogleScopes.Standard, scope => Assert.Contains(scope, scopes));
        Assert.Contains(GoogleScopes.Location, scopes);
        Assert.Empty(GoogleTokens.ReadScopes(GoogleScopes.Location));
        Assert.Contains(GoogleScopes.Nutrition, scopes);
        Assert.Contains(GoogleScopes.Ecg, scopes);
        Assert.DoesNotContain(GoogleScopes.Mindfulness, scopes);
        Assert.DoesNotContain(GoogleScopes.Rhythm, scopes);
        Assert.DoesNotContain(scopes, s => s.Contains("cloud-platform"));
    }

    [Fact]
    public async Task GpsRequiresBothGrantsAndAnOwnedWorkoutAndIsNeverSyncedOrStored()
    {
        Task<HttpResponseMessage> Route(string id = FakeGoogle.RunId, string origin = Origin) =>
            Send("api/workouts/route", HttpMethod.Post, origin, JsonContent.Create(new { id }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Route()).StatusCode);
        google.IncludeActivity = true;
        await SignIn("alice");
        await Dashboard(sync: true);
        Assert.Equal(HttpStatusCode.Forbidden, (await Route()).StatusCode);
        google.IncludeLocation = true;
        await SignIn("alice");
        var view = await Dashboard(sync: true);
        Assert.Contains(FakeGoogle.RunId, view.GetRawText());
        Assert.Equal(HttpStatusCode.NotFound, (await Route("../42")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Route("123456789")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Route(origin: "https://other.example")).StatusCode);
        var indoor = await (await Route("378")).Content.ReadFromJsonAsync<WorkoutRoute>();
        Assert.Empty(indoor!.Segments);
        Assert.Equal(0, google.RouteCount);

        google.RejectFirstExport = true;
        var response = await Route();
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var result = await response.Content.ReadFromJsonAsync<WorkoutRoute>();
        var segment = Assert.Single(result!.Segments);
        Assert.Equal([47.12345, -122.98765], segment[0]);
        Assert.Equal(1, google.RefreshCount);
        Assert.Equal(2, google.RouteCount);
        var store = app.Services.GetRequiredService<AccountStore>();
        var account = store.Read(Assert.Single(store.Owners()))!;
        Assert.Equal("rotated", account.Grant.RefreshToken);
        Assert.DoesNotContain("47.12345", JsonSerializer.Serialize(account));
        Assert.DoesNotContain("47.12345", (await Dashboard()).GetRawText());
        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        Assert.Equal(HttpStatusCode.NotFound, (await Route()).StatusCode);
        Assert.Equal(2, google.RouteCount);
    }

    [Fact]
    public async Task InvalidOrUnavailableGpsDoesNotAffectTheWorkoutOrExposeTheExport()
    {
        google.IncludeActivity = google.IncludeLocation = true;
        await SignIn("alice");
        var before = await Dashboard(sync: true);
        google.Tcx = "<TrainingCenterDatabase>private, incomplete TCX";
        var response = await Send("api/workouts/route", HttpMethod.Post, content: JsonContent.Create(new { id = FakeGoogle.RunId }));
        Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
        Assert.DoesNotContain("private", await response.Content.ReadAsStringAsync());
        Assert.Equal(before.GetProperty("days").ToString(), (await Dashboard()).GetProperty("days").ToString());
    }

    [Fact]
    public async Task ExpiringGrantThatLosesLocationStopsBeforeExportAndKeepsWorkoutSummaries()
    {
        google.IncludeActivity = google.IncludeLocation = true;
        await SignIn("alice");
        var before = await Dashboard(sync: true);
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var account = store.Read(owner)!;
        store.Save(owner, account with { Grant = account.Grant with { ExpiresAt = DateTimeOffset.UnixEpoch } });
        google.DropLocationOnRefresh = true;
        var response = await Send("api/workouts/route", HttpMethod.Post, content: JsonContent.Create(new { id = FakeGoogle.RunId }));
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(0, google.RouteCount);
        var after = await Dashboard();
        Assert.DoesNotContain("location", after.GetProperty("grants").ToString());
        Assert.Equal(before.GetProperty("days").ToString(), after.GetProperty("days").ToString());
    }

    [Fact]
    public async Task LinksFollowTheSelectedWorkoutThroughSyncAndAreEncryptedAndPrivate()
    {
        const string strava = "https://www.strava.com/activities/976543210987";
        const string endurain = "https://apps.example.org/endurain/activity/e2b8Db71-4e76-44d5-8a42-030169b4e519";
        Task<HttpResponseMessage> Save(string? strava, string? endurain, string id = FakeGoogle.RunId) =>
            Send("api/workouts/links", HttpMethod.Post, content: JsonContent.Create(new { id, links = new { strava, endurain } }));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Save(strava, endurain)).StatusCode);
        google.IncludeActivity = true;
        await SignIn("alice");
        Assert.Equal(HttpStatusCode.NotFound, (await Save(strava, endurain)).StatusCode);
        await Dashboard(sync: true);
        Assert.Equal(HttpStatusCode.NotFound, (await Save(strava, null, "999")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save("https://www.strava.com.example.org/activities/1", null)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(null, endurain + "?access_token=private")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(null, endurain[..^1])).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(null, "https://alice@example.org/activity/1")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Save(null, "javascript:alert(1)")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Save(null, "https://fitness.example.org/activity/485")).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await Save(strava, endurain)).StatusCode);
        var linked = (await Dashboard(sync: true)).GetProperty("workoutLinks").GetProperty(FakeGoogle.RunId);
        Assert.Equal(strava, linked.GetProperty("strava").GetString());
        Assert.Equal(endurain, linked.GetProperty("endurain").GetString());
        Assert.Equal(0, google.RouteCount);
        var disk = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Database));
        Assert.DoesNotContain(strava, disk);
        Assert.DoesNotContain(endurain, disk);
        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        Assert.Empty((await Dashboard(sync: true)).GetProperty("workoutLinks").EnumerateObject());
        await Send("api/logout", HttpMethod.Post);
        await SignIn("alice");
        Assert.Equal(HttpStatusCode.NoContent, (await Save(null, null)).StatusCode);
        Assert.Empty((await Dashboard()).GetProperty("workoutLinks").EnumerateObject());
        Assert.Equal(HttpStatusCode.NoContent, (await Save(strava, null)).StatusCode);
        google.HideWorkouts = true;
        Assert.Empty((await Dashboard(sync: true)).GetProperty("workoutLinks").EnumerateObject());
        google.HideWorkouts = false;
        Assert.Empty((await Dashboard(sync: true)).GetProperty("workoutLinks").EnumerateObject());
    }

    [Fact]
    public async Task ProfileOnlySavesVerifiedKeysAndUsesTheOwnersConnectionForAnOwnedWorkout()
    {
        const string site = "https://fitness.example.org";
        var key = "demo_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(24));
        Task<HttpResponseMessage> Connect(string url, string apiKey) =>
            Send("api/endurain/connect", HttpMethod.Post, content: JsonContent.Create(new { baseUrl = url, apiKey }));
        async Task<JsonElement> Read(string id = FakeGoogle.RunId)
        {
            var response = await Send("api/workouts/endurain", HttpMethod.Post, content: JsonContent.Create(new { id }));
            response.EnsureSuccessStatusCode();
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.DoesNotContain(key, result.GetRawText());
            return result.GetProperty("activity");
        }

        Assert.Equal(HttpStatusCode.Unauthorized, (await Connect(site, key)).StatusCode);
        google.IncludeActivity = true;
        await SignIn("alice");
        await Dashboard(sync: true);
        Assert.Equal(HttpStatusCode.BadRequest, (await Connect(site + "?q=x", key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Connect("http://fitness.example.org", key)).StatusCode);
        Assert.Equal(0, google.EndurainCalls);
        google.ExpectedKey = key;
        Assert.Equal(HttpStatusCode.NoContent, (await Connect(site, key)).StatusCode);
        Assert.Equal(1, google.EndurainCalls);
        var rejected = await Connect(site, key + "wrong");
        Assert.Equal(HttpStatusCode.BadGateway, rejected.StatusCode);
        Assert.DoesNotContain(key, await rejected.Content.ReadAsStringAsync());
        var view = await Dashboard(sync: true);
        Assert.Equal(site, view.GetProperty("endurainUrl").GetString());
        Assert.DoesNotContain(key, view.GetRawText());
        Assert.DoesNotContain(key, Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Database)));
        Assert.Equal(JsonValueKind.Null, (await Read("999")).ValueKind);
        Assert.Equal(2, google.EndurainCalls);
        var matched = await Read();
        Assert.Equal("https://www.strava.com/activities/4832123456789876", matched.GetProperty("links").GetProperty("strava").GetString());
        Assert.Equal(142, matched.GetProperty("samples")[0].GetProperty("bpm").GetInt32());
        Assert.Equal(4, google.EndurainCalls);
        Assert.DoesNotContain("4832123456789876", (await Dashboard()).GetRawText());

        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        Assert.Equal(JsonValueKind.Null, (await Dashboard(sync: true)).GetProperty("endurainUrl").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await Read()).ValueKind);
        await Send("api/logout", HttpMethod.Post);
        await SignIn("alice");
        Assert.Equal(HttpStatusCode.NoContent, (await Send("api/endurain/disconnect", HttpMethod.Post)).StatusCode);
        Assert.Equal(JsonValueKind.Null, (await Read()).ValueKind);
        Assert.Equal(4, google.EndurainCalls);
        Assert.Equal(JsonValueKind.Null, (await Dashboard()).GetProperty("endurainUrl").ValueKind);
    }

    [Fact]
    public async Task LayoutSurvivesSyncAndIsPrivateToItsOwner()
    {
        var layout = new DashboardLayout(new() { ["today"] = ["mainSleepMinutes", "sleepEfficiency"] },
            "mainSleepMinutes", 450, 8, 17, 450, null, null, ["health", "sleep"], "https://apps.example.org/endurain");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/layout", HttpMethod.Post, content: JsonContent.Create(layout))).StatusCode);
        Assert.Equal("?connection=connected", await SignIn("alice"));
        Assert.Equal(HttpStatusCode.NoContent, (await Send("api/layout", HttpMethod.Post, content: JsonContent.Create(layout))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("api/layout", HttpMethod.Post,
            content: JsonContent.Create(layout with { LastHour = 8 }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("api/layout", HttpMethod.Post,
            content: JsonContent.Create(layout with { WorkoutViews = ["today", "today"] }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("api/layout", HttpMethod.Post,
            content: JsonContent.Create(layout with { WeeklyCardioTarget = 0 }))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send("api/layout", HttpMethod.Post,
            content: JsonContent.Create(layout with { EndurainBaseUrl = "https://example.org/?key=private" }))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("api/layout", HttpMethod.Post, "https://wrong.example",
            JsonContent.Create(layout))).StatusCode);
        var preferences = (await Dashboard(sync: true)).GetProperty("layout");
        Assert.Equal(["health", "sleep"], preferences.GetProperty("workoutViews").Deserialize<string[]>()!);
        Assert.Equal(layout.EndurainBaseUrl, preferences.GetProperty("endurainBaseUrl").GetString());
        Assert.Equal(450, preferences.GetProperty("target").GetInt32());
        Assert.Equal("sleepEfficiency", preferences.GetProperty("panels").GetProperty("today")[1].GetString());
        await Send("api/logout", HttpMethod.Post);
        Assert.Equal("?connection=connected", await SignIn("bob"));
        Assert.Equal(JsonValueKind.Null, (await Dashboard()).GetProperty("layout").ValueKind);
    }

    [Fact]
    public async Task AndroidValuesAreDatedPrivateAndCannotOverrideGoogleStreams()
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow);
        async Task<HttpStatusCode> Save(DateOnly date, Dictionary<string, double> values)
        {
            using var response = await Send("api/android-readings", HttpMethod.Post,
                content: JsonContent.Create(new AndroidReadings(date, values)));
            return response.StatusCode;
        }
        Assert.Equal(HttpStatusCode.Unauthorized, await Save(today, new() { ["readiness"] = 50 }));
        await SignIn("alice");
        Assert.Equal(HttpStatusCode.BadRequest, await Save(today, new() { ["sleepScore"] = 101 }));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(today, new() { ["sleepMinutes"] = 440 }));
        Assert.Equal(HttpStatusCode.BadRequest, await Save(today.AddDays(-91), new() { ["cardioLoad"] = 12 }));
        Assert.Equal(HttpStatusCode.NoContent, await Save(today, new() { ["sleepScore"] = 78, ["readiness"] = 64 }));
        var day = Assert.Single((await Dashboard(sync: true)).GetProperty("androidDays").EnumerateArray());
        Assert.Equal(78, day.GetProperty("values").GetProperty("sleepScore").GetInt32());
        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        Assert.Empty((await Dashboard()).GetProperty("androidDays").EnumerateArray());
        await Send("api/logout", HttpMethod.Post);
        await SignIn("alice");
        Assert.Single((await Dashboard()).GetProperty("androidDays").EnumerateArray());
        Assert.Equal(HttpStatusCode.NoContent, await Save(today, []));
        Assert.Empty((await Dashboard()).GetProperty("androidDays").EnumerateArray());
    }

    private async Task<JsonElement> Dashboard(bool sync = false)
    {
        using var response = sync ? await Send("api/sync", HttpMethod.Post) : await Send("api/dashboard");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var view = await response.Content.ReadFromJsonAsync<JsonElement>();
        var json = view.GetRawText();
        foreach (var value in new[] { "raw Google message", "private-metadata", "987654321000", "healthUserId",
                     "\"1234\"", "example-access", "private-refresh" })
            Assert.DoesNotContain(value, json);
        return view;
    }

    private static void AssertHistory(JsonElement view, (string Operation, string Reason) denial, params string[] outcomes)
    {
        var history = view.GetProperty("syncHistory");
        Assert.Equal(outcomes.Length, history.GetArrayLength());
        var previous = DateTimeOffset.MaxValue;
        for (var i = 0; i < outcomes.Length; i++)
        {
            var entry = history[i];
            var at = entry.GetProperty("at").GetDateTimeOffset();
            Assert.InRange(at, DateTimeOffset.UnixEpoch, previous);
            previous = at;
            Assert.Equal("manual", entry.GetProperty("trigger").GetString());
            Assert.Equal(outcomes[i], entry.GetProperty("outcome").GetString());
            Assert.True(entry.GetProperty("durationMs").GetDouble() >= 0);
            var issues = entry.GetProperty("issues").EnumerateArray();
            if (outcomes[i] == "success")
                Assert.Empty(issues);
            else
            {
                var issue = Assert.Single(issues);
                Assert.Equal(denial.Operation, issue.GetProperty("operation").GetString());
                Assert.Equal(denial.Reason == "ACCOUNT_NOT_LINKED" ? 400 : 403, issue.GetProperty("status").GetInt32());
                Assert.Equal(denial.Reason, issue.GetProperty("reason").GetString());
            }
        }
    }

    private async Task<string> SignIn(string account)
    {
        var challenge = await Send("api/google/connect", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var values = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        Assert.Equal(Callback, values["redirect_uri"].ToString());
        Assert.Equal("offline", values["access_type"].ToString());
        Assert.Equal("S256", values["code_challenge_method"].ToString());
        var scopes = values["scope"].ToString().Split(' ');
        Assert.Equal(5, scopes.Length);
        Assert.All(GoogleScopes.Standard, scope => Assert.Contains(scope, scopes));
        google.Nonce = values["nonce"].ToString();
        google.Account = account;
        var callback = await Send(QueryHelpers.AddQueryString("oauth/google/callback?code=example", "state", values["state"].ToString()));
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return new Uri(browser.BaseAddress!, callback.Headers.Location!).Query;
    }

    private async Task<HttpResponseMessage> Send(string path, HttpMethod? method = null, string origin = Origin,
        HttpContent? content = null)
    {
        var uri = new Uri(browser.BaseAddress!, path);
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, uri) { Content = content };
        if (cookies.GetCookieHeader(uri) is { Length: > 0 } cookie)
            request.Headers.Add("Cookie", cookie);
        if (method == HttpMethod.Post)
        {
            request.Headers.Add("Origin", origin);
            if (path == "api/google/connect")
                request.Content ??= new FormUrlEncodedContent([new("timeZone", "UTC")]);
            else
                request.Headers.Add("X-Dashboard-Request", "1");
        }
        var response = await browser.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
            foreach (var value in values)
                cookies.SetCookies(uri, value);
        return response;
    }

    public async Task DisposeAsync()
    {
        browser.Dispose();
        await app.DisposeAsync();
        google.Dispose();
        directory.Delete(true);
    }

    private sealed class FakeGoogle : HttpMessageHandler, IHttpClientFactory
    {
        private const string Issuer = "https://accounts.google.com";
        private readonly RSA rsa = RSA.Create(2048);
        private readonly DateTime yesterday = DateTime.UtcNow.AddDays(-1);
        internal string Nonce { get; set; } = "";
        internal string Account { get; set; } = "";
        internal bool Verified { get; set; } = true;
        internal bool Revoked { get; private set; }
        internal bool Unavailable { get; set; }
        internal bool IncludeMetrics { get; set; }
        internal bool IncludeActivity { get; set; }
        internal bool HideWorkouts { get; set; }
        internal bool IncludeLocation { get; set; }
        internal bool DropLocationOnRefresh { get; set; }
        internal bool RejectFirstExport { get; set; }
        internal int EndurainCalls { get; private set; }
        internal string? ExpectedKey { get; set; }
        internal int RouteCount { get; private set; }
        internal const string RunId = "2026443605080188808";
        internal string Tcx { get; set; } = """
            <TrainingCenterDatabase xmlns="http://www.garmin.com/xmlschemas/TrainingCenterDatabase/v2">
              <Activities><Activity Sport="Running"><Lap><Track>
                <Trackpoint><Position><LatitudeDegrees>47.12345</LatitudeDegrees><LongitudeDegrees>-122.98765</LongitudeDegrees></Position></Trackpoint>
                <Trackpoint><Position><LatitudeDegrees>47.124</LatitudeDegrees><LongitudeDegrees>-122.989</LongitudeDegrees></Position></Trackpoint>
              </Track></Lap></Activity></Activities>
            </TrainingCenterDatabase>
            """;
        internal int Change { get; set; }
        internal (string Operation, string Reason)? Denied { get; set; }
        internal bool ShortLived { get; set; }
        internal int RefreshCount { get; private set; }
        internal int RefreshTimeouts { get; set; }
        internal int SleepTimeouts { get; set; }
        internal int SleepRequests { get; private set; }
        internal string? SleepFilter { get; private set; }
        internal TaskCompletionSource? SleepRelease { get; set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false)
        {
            BaseAddress = new Uri(name == "health" ? "https://health.googleapis.com/v4/" : "https://oauth2.googleapis.com/")
        };

        internal void Configure(OpenIdConnectOptions options)
        {
            options.Configuration = new OpenIdConnectConfiguration
            {
                Issuer = Issuer,
                AuthorizationEndpoint = Issuer + "/o/oauth2/v2/auth",
                TokenEndpoint = "https://oauth2.googleapis.com/token",
                SigningKeys = { new RsaSecurityKey(rsa) }
            };
            options.Backchannel = CreateClient("oauth");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.Host == "fitness.example.org")
            {
                EndurainCalls++;
                Assert.Null(request.Headers.Authorization);
                Assert.Equal(HttpMethod.Get, request.Method);
                var key = Assert.Single(request.Headers.GetValues("X-API-Key"));
                Assert.DoesNotContain(key, request.RequestUri.AbsoluteUri);
                if (key != ExpectedKey)
                    return new HttpResponseMessage(HttpStatusCode.Unauthorized) { Content = new StringContent(key) };
                if (request.RequestUri.AbsolutePath.EndsWith("/streams"))
                    return Json(new { offsets_ms = new[] { 0, 5000 }, heart_rate = new[] { 142, 149 } });
                Assert.Equal("/api/v1/activities", request.RequestUri.AbsolutePath);
                var run = new
                {
                    id = "c6486239-d626-49a7-9c5f-e39ab89f61bd", activity_type = "run", start_time = yesterday.Date.AddHours(8),
                    total_elapsed_time = 900, strava_activity_id = 4832123456789876L
                };
                return Json(new { items = new[] { run }, total = 1 });
            }
            Assert.False(request.Headers.Contains("X-API-Key"));
            if (request.RequestUri!.AbsolutePath == "/revoke")
            {
                Revoked = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (request.RequestUri.AbsolutePath == "/token")
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                if (form["grant_type"] == "refresh_token")
                {
                    RefreshCount++;
                    if (RefreshTimeouts > 0)
                    {
                        RefreshTimeouts--;
                        throw new TaskCanceledException("private network cause");
                    }
                    if (form["refresh_token"] == "rotated")
                        return new HttpResponseMessage(HttpStatusCode.BadRequest)
                        {
                            Content = JsonContent.Create(new { error = "invalid_grant" })
                        };
                    Assert.Equal("private-refresh", form["refresh_token"].ToString());
                    if (DropLocationOnRefresh)
                        return Json(new { access_token = "renewed", refresh_token = "rotated", expires_in = 3600,
                            scope = GoogleScopes.Activity + " " + GoogleScopes.Sleep });
                    return Json(new { access_token = "renewed", refresh_token = "rotated", expires_in = 3600 });
                }
                Assert.Equal(Callback, form["redirect_uri"].ToString());
                Assert.NotEmpty(form["code_verifier"].ToString());
                var jwt = new JwtSecurityToken(Issuer, "test-client",
                    [new Claim("sub", Account), new Claim("email", Account + "@example.test"),
                     new Claim("email_verified", Verified.ToString(), ClaimValueTypes.Boolean),
                     new Claim("nonce", Nonce), new Claim("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)],
                    expires: DateTime.UtcNow.AddMinutes(5),
                    signingCredentials: new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256));
                return Json(new
                {
                    id_token = new JwtSecurityTokenHandler().WriteToken(jwt),
                    token_type = "Bearer",
                    access_token = "example-access",
                    refresh_token = "private-refresh",
                    expires_in = ShortLived ? 5 : 3600,
                    scope = "openid email " + GoogleScopes.Sleep + (IncludeMetrics ? " " + GoogleScopes.Metrics : "")
                        + (IncludeActivity ? " " + GoogleScopes.Activity : "") + (IncludeLocation ? " " + GoogleScopes.Location : "")
                });
            }
            var path = request.RequestUri.AbsolutePath;
            if (path == Reconcile("sleep"))
            {
                SleepRequests++;
                SleepFilter = QueryHelpers.ParseQuery(request.RequestUri.Query)["filter"].ToString();
                if (SleepRelease != null) await SleepRelease.Task.WaitAsync(ct);
                if (SleepTimeouts > 0)
                {
                    SleepTimeouts--;
                    throw new TaskCanceledException("private upstream message");
                }
            }
            if (path.EndsWith(":exportExerciseTcx"))
            {
                RouteCount++;
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.Equal($"/v4/users/me/dataTypes/exercise/dataPoints/{RunId}:exportExerciseTcx?alt=media", request.RequestUri.PathAndQuery);
                Assert.Equal(RefreshCount > 0 ? "Bearer renewed" : "Bearer example-access", request.Headers.Authorization?.ToString());
                if (RejectFirstExport && RouteCount == 1) return new HttpResponseMessage(HttpStatusCode.Unauthorized);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(Tcx, Encoding.UTF8, "application/tcx+xml") };
            }
            var date = new { yesterday.Year, yesterday.Month, yesterday.Day };
            if (IncludeActivity && !HideWorkouts && path == Reconcile("exercise"))
            {
                object Workout(string id, string type, int hours, bool hasGps) => new
                {
                    dataPointName = $"users/987654321000/dataTypes/exercise/dataPoints/{id}",
                    exercise = new
                    {
                        exerciseType = type, exerciseMetadata = new { hasGps },
                        interval = new { civilStartTime = new { date, time = new { hours } },
                            startTime = yesterday.Date.AddHours(hours), endTime = yesterday.Date.AddHours(hours).AddMinutes(15) }
                    }
                };
                return Json(new { dataPoints = new[] { Workout(RunId, "RUNNING", 8, true), Workout("378", "YOGA", 14, false) } });
            }
            if (IncludeActivity && path != Reconcile("sleep")) return Json(new { });
            if (IncludeMetrics && path != Reconcile("sleep") && path != Reconcile("daily-resting-heart-rate")
                && path != Reconcile("daily-heart-rate-variability")) return Json(new { });
            Assert.Equal(HttpMethod.Get, request.Method);
            if (Denied is { } denied && path == Reconcile(denied.Operation))
                return Denial(denied.Reason);
            if (Unavailable)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            if (path == Reconcile("daily-resting-heart-rate"))
                return Point(new { dailyRestingHeartRate = new { date, beatsPerMinute = 62 + Change } });
            if (path == Reconcile("daily-heart-rate-variability"))
                return Point(new { dailyHeartRateVariability = new { date, averageHeartRateVariabilityMilliseconds = 38 + Change } });
            Assert.Equal(Reconcile("sleep"), path);
            var interval = new { civilEndTime = new { date } };
            return Point(new { sleep = new { interval, summary = new { minutesAsleep = 412 + Change } } });

            static string Reconcile(string metric) => $"/v4/users/me/dataTypes/{metric}/dataPoints:reconcile";
            static HttpResponseMessage Point(object point) => Json(new { dataPoints = new[] { point } });
        }

        private static HttpResponseMessage Denial(string reason)
        {
            var info = new Dictionary<string, object>
            {
                ["@type"] = "type.googleapis.com/google.rpc.ErrorInfo",
                ["reason"] = reason,
                ["domain"] = "health.googleapis.com",
                ["metadata"] = new { consumer = "projects/987654321000", service = "private-metadata", healthUserId = "1234" }
            };
            var unlinked = reason == "ACCOUNT_NOT_LINKED";
            var code = unlinked ? HttpStatusCode.BadRequest : HttpStatusCode.Forbidden;
            var status = unlinked ? "FAILED_PRECONDITION" : "PERMISSION_DENIED";
            var error = new { code = (int)code, status, message = "raw Google message", details = new[] { info } };
            return new HttpResponseMessage(code) { Content = JsonContent.Create(new { error }) };
        }

        private static HttpResponseMessage Json<T>(T value) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        protected override void Dispose(bool disposing)
        {
            if (disposing) rsa.Dispose();
            base.Dispose(disposing);
        }
    }
}
