using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.DependencyInjection;

namespace HealthDashboard.Tests;

public sealed partial class SignInTests
{
    private const string LeaderboardPath = "api/leaderboard";
    private sealed record Board(string? Name, string? Code, Period Week, Period Last7, Period LastWeek);
    private sealed record Period(DateOnly From, DateOnly Through, Standing[] Rows);
    private sealed record Standing(string Name, int? Steps, int Days, int? Rank, bool You);

    // Fail on any extra fields, especially account identifiers or other health metrics.
    private static readonly JsonSerializerOptions BoardJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true
    };

    private Task<HttpResponseMessage> ChangeBoard(object change) =>
        Send(LeaderboardPath, HttpMethod.Post, content: JsonContent.Create(change));

    private async Task<Board> Leaderboard(object? change = null)
    {
        using var response = change == null ? await Send(LeaderboardPath) : await ChangeBoard(change);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return (await response.Content.ReadFromJsonAsync<Board>(BoardJson))!;
    }

    [Fact]
    public async Task StepLeaderboardIsPrivateUntilInvitedAndLeavingImmediatelyStopsSharing()
    {
        google.IncludeActivity = true;
        await SignIn("alice");
        var created = await Leaderboard(new { action = "create", name = "River Otter" });
        Assert.Matches("^[0-9A-Fa-f]{24}$", created.Code!);
        Assert.DoesNotContain(created.Code!, (await Dashboard()).GetRawText());
        var disk = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Database));
        Assert.DoesNotContain(created.Code!, disk);
        Assert.DoesNotContain("River Otter", disk);

        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        var solo = await Leaderboard();
        Assert.Null(solo.Code);
        Assert.Null(solo.Name);
        Assert.Equal(new Standing("You", null, 0, null, true), Assert.Single(solo.Week.Rows));
        var separate = await Leaderboard(new { action = "create", name = "River Otter" });
        Assert.NotEqual(created.Code, separate.Code);
        Assert.Single(separate.Week.Rows);
        var join = new { action = "join", name = "Fox", code = created.Code!.ToLowerInvariant() };
        Assert.Equal(HttpStatusCode.Conflict, (await ChangeBoard(join)).StatusCode);
        Assert.Null((await Leaderboard(new { action = "leave" })).Code);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeBoard(join with { code = separate.Code! })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await ChangeBoard(join with { name = " river otter " })).StatusCode);
        Assert.Null((await Leaderboard()).Code);

        var shared = await Leaderboard(join);
        Assert.Equal(created.Code, shared.Code);
        Assert.Equal([new Standing("Fox", null, 0, null, true), new Standing("River Otter", null, 0, null, false)], shared.Week.Rows);
        Assert.Equal(HttpStatusCode.Conflict, (await ChangeBoard(new { action = "rename", name = "RIVER OTTER" })).StatusCode);
        Assert.Equal("Fox-2", (await Leaderboard(new { action = "rename", name = "Fox-2" })).Name);
        await Send("api/logout", HttpMethod.Post);
        await SignIn("alice");
        Assert.Contains((await Leaderboard()).Week.Rows, row => row is { Name: "Fox-2", You: false });
        Assert.Equal("You", Assert.Single((await Leaderboard(new { action = "leave" })).Week.Rows).Name);
        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        Assert.Equal("Fox-2", Assert.Single((await Leaderboard()).Week.Rows).Name);
    }

    [Fact]
    public async Task StepLeaderboardRequiresAnAllowedAccountWithCurrentActivityAccess()
    {
        var create = new { action = "create", name = "A" };
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(LeaderboardPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ChangeBoard(create)).StatusCode);
        await SignIn("alice");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(LeaderboardPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ChangeBoard(create)).StatusCode);
        google.IncludeActivity = true;
        await SignIn("alice");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(LeaderboardPath, HttpMethod.Post, "https://other.example",
            JsonContent.Create(create))).StatusCode);
        var code = (await Leaderboard(create)).Code;
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var alice = store.ReadMetadata(owner)!;
        await Send("api/logout", HttpMethod.Post);
        await SignIn("bob");
        var join = new { action = "join", name = "B", code };
        var allowed = app.Services.GetRequiredService<DashboardSettings>().AllowedEmails;
        allowed.Remove(alice.Email);
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeBoard(join)).StatusCode);
        allowed.Add(alice.Email);
        Assert.Equal(2, (await Leaderboard(join)).Week.Rows.Length);
        store.SaveMetadata(owner, alice with { ReconnectRequired = true });
        Assert.Equal("B", Assert.Single((await Leaderboard()).Week.Rows).Name);
        store.SaveMetadata(owner, alice with { Grant = alice.Grant with { Scopes = [GoogleScopes.Sleep] } });
        Assert.Equal("B", Assert.Single((await Leaderboard()).Week.Rows).Name);
        google.IncludeActivity = false;
        await SignIn("bob");
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(LeaderboardPath)).StatusCode);
        google.IncludeActivity = true;
        await SignIn("bob");
        Assert.Null((await Leaderboard()).Code);
        allowed.Remove("bob@example.test");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(LeaderboardPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await ChangeBoard(new { action = "rename", name = "C" })).StatusCode);
    }

    [Fact]
    public async Task StepLeaderboardRanksOnlyDailyStepsInTheViewersCalendarWindows()
    {
        google.IncludeActivity = true;
        await SignIn("alice");
        await Leaderboard(new { action = "create", name = "A" });
        var store = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(store.Owners());
        var now = DateTimeOffset.UtcNow;
        var zone = now.Hour < 11 ? "Etc/GMT+12" : "Pacific/Kiritimati";
        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeBySystemTimeZoneId(now, zone).DateTime);
        var weekDays = today.DayOfWeek == DayOfWeek.Sunday ? 7 : (int)today.DayOfWeek;
        var monday = today.AddDays(1 - weekDays);
        var account = store.ReadMetadata(owner)! with { TimeZone = zone };
        store.Save(owner, account with
        {
            Days = Enumerable.Range(-14, 16).Select(offset =>
                new HealthDay(today.AddDays(offset), offset == 0 ? 900 : 100, SleepMinutes: 456)).ToArray()
        });
        Peer("B", new(today, 1500));
        Peer("C", new(today, 0));
        Peer("D", new(today)
        {
            HourlySteps = [700],
            Workouts = [new("RUNNING", 0, 30, 30, null, null, null, 9000, null, null, null, null,
                null, null, null, null, null, null, null, null, null, null, null)]
        });

        var board = await Leaderboard();
        Assert.Equal((monday, today), (board.Week.From, board.Week.Through));
        Assert.Equal(new Standing("A", 800 + weekDays * 100, weekDays, weekDays == 7 ? 1 : 2, true),
            Assert.Single(board.Week.Rows, row => row.You));
        Assert.Equal((today.AddDays(-6), today), (board.Last7.From, board.Last7.Through));
        Assert.Equal([
            new Standing("A", 1500, 7, 1, true), new Standing("B", 1500, 1, 1, false),
            new Standing("C", 0, 1, 3, false), new Standing("D", null, 0, null, false)
        ], board.Last7.Rows);
        Assert.Equal((monday.AddDays(-7), monday.AddDays(-1)), (board.LastWeek.From, board.LastWeek.Through));
        Assert.Equal(new Standing("A", 700, 7, 1, true), board.LastWeek.Rows[0]);
        Assert.All(board.LastWeek.Rows.Skip(1), row => Assert.Null(row.Rank));

        void Peer(string name, HealthDay day)
        {
            var email = name + "@example.test";
            app.Services.GetRequiredService<DashboardSettings>().AllowedEmails.Add(email);
            store.Save("owner-" + name, account with { Email = email, StepBoard = account.StepBoard! with { Name = name }, Days = [day] });
        }
    }

    [Fact]
    public async Task StepLeaderboardRejectsMalformedRequestsWithoutChangingMembership()
    {
        google.IncludeActivity = true;
        await SignIn("alice");
        using var malformed = new StringContent("{", Encoding.UTF8, "application/json");
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(LeaderboardPath, HttpMethod.Post, content: malformed)).StatusCode);
        foreach (var name in new[] { null, "", "   ", "name@example.test", "https://example.test", "example.test",
                     "Tab\t", "\nControl", "abc\u202Edef", new string('a', 33) })
            Assert.Equal(HttpStatusCode.BadRequest, (await ChangeBoard(new { action = "create", name })).StatusCode);
        foreach (var request in new object[]
        {
            new { }, new { action = "delete" }, new { action = "rename", name = "A" },
            new { action = "create", name = "A", code = new string('a', 24) },
            new { action = "create", name = "A", owner = "another" }, new { action = "create", name = 12 },
            new { action = "join", name = "A" }, new { action = "join", name = "A", code = new string('z', 24) }
        })
            Assert.Equal(HttpStatusCode.BadRequest, (await ChangeBoard(request)).StatusCode);
        Assert.Null((await Leaderboard()).Code);
        var valid = new string('a', 32);
        await Leaderboard(new { action = "create", name = valid });
        Assert.Equal(HttpStatusCode.BadRequest, (await ChangeBoard(new { action = "rename", name = "@name" })).StatusCode);
        Assert.Equal(valid, (await Leaderboard()).Name);
    }
}
