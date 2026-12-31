using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace HealthDashboard;

internal sealed record StepMembership(string Name, string Code);

internal static class StepLeaderboard
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record Change(string? Action, string? Name = null, string? Code = null);

    internal static void Map(WebApplication app, DashboardSettings settings)
    {
        app.MapGet("/api/leaderboard", (HttpContext context, HealthAccounts accounts) =>
            Respond(context, accounts, null));
        app.MapPost("/api/leaderboard", (HttpContext context, HealthAccounts accounts, Change change) =>
            Respond(context, accounts, change));

        async Task<IResult> Respond(HttpContext context, HealthAccounts accounts, Change? change)
        {
            var user = DashboardUser.From(context.User, settings);
            if (user == null) return Results.Json(new { error = "Please sign in again." }, statusCode: 401);
            return await accounts.StepLeaderboardAsync(user.Owner, change, context.RequestAborted);
        }
    }
}

internal sealed partial class HealthAccounts
{
    private readonly Lock stepMemberships = new();

    private bool CanShareSteps(HealthAccount account) =>
        settings.Allows(account.Email) && account.Grant.Scopes.Contains(GoogleScopes.Activity) &&
        !account.ReconnectRequired && account.SyncAction is not ("link-account" or "reconnect");

    internal async Task<IResult> StepLeaderboardAsync(string owner, StepLeaderboard.Change? change, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            if (account == null || !CanShareSteps(account))
                return Results.Json(new { error = "Connect Google Health with Activity access first." }, statusCode: 403);
            var board = account.StepBoard;
            if (change != null)
            {
                var name = change.Name?.Trim(' ').Normalize();
                if (change.Action is "create" or "join" or "rename" &&
                    (name is not { Length: >= 1 and <= 32 } || !name.Any(char.IsLetterOrDigit) ||
                     name.Any(c => !char.IsLetterOrDigit(c) && c is not (' ' or '-' or '_' or '\''))))
                    return Results.BadRequest(new { error = "Use a nickname of 1–32 letters, numbers, spaces, hyphens, underscores or apostrophes." });

                switch (change)
                {
                    case { Action: "leave", Name: null, Code: null }:
                        board = null;
                        break;
                    case { Action: "create" or "join" } when board != null:
                        return Results.Conflict(new { error = "Leave your current leaderboard first." });
                    case { Action: "create", Code: null }:
                        board = new(name!, RandomNumberGenerator.GetHexString(24));
                        break;
                    case { Action: "join", Code: { Length: 24 } code } when code.All(char.IsAsciiHexDigit):
                        board = new(name!, code.ToUpperInvariant());
                        break;
                    case { Action: "rename", Code: null } when board != null:
                        board = board with { Name = name! };
                        break;
                    default:
                        return Results.BadRequest(new { error = "Check the leaderboard action and invite code." });
                }
            }

            // Owner gates protect sync edits. Joins and renames also need an atomic check across owners.
            lock (stepMemberships)
            {
                var members = new List<(string Owner, string Name)> { (owner, board?.Name ?? "You") };
                if (board != null)
                {
                    var duplicate = false;
                    foreach (var other in store.Owners())
                    {
                        ct.ThrowIfCancellationRequested();
                        if (other == owner || store.ReadMetadata(other) is not { StepBoard: { } peer } candidate ||
                            peer.Code != board.Code) continue;
                        if (change?.Action == "create")
                            return Results.Conflict(new { error = "Could not create a new invite code. Please try again." });
                        duplicate |= string.Equals(peer.Name, board.Name, StringComparison.OrdinalIgnoreCase);
                        if (CanShareSteps(candidate)) members.Add((other, peer.Name));
                    }
                    if (change?.Action == "join" && members.Count == 1)
                        return Results.BadRequest(new { error = "This invite code is not active." });
                    if (change != null && duplicate)
                        return Results.Conflict(new { error = "That nickname is taken on this leaderboard." });
                }
                if (board != account.StepBoard) store.SaveMetadata(owner, account with { StepBoard = board });
                return Results.Ok(StepStandings(owner, board, Today(account.TimeZone), members));
            }
        }
        finally { gate.Release(); }
    }

    private sealed record StepRow(string Name, double? Steps, int Days, int? Rank, bool You);

    private object StepStandings(string owner, StepMembership? board, DateOnly today, List<(string Owner, string Name)> members)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var previous = monday.AddDays(-7);
        var readings = members.Select(member => new
        {
            member.Name,
            You = member.Owner == owner,
            Days = store.ReadDays(member.Owner, previous, today).Where(d => d.Steps >= 0)
                .Select(d => (d.Date, d.Steps)).ToArray()
        }).ToArray();
        return new
        {
            name = board?.Name,
            code = board?.Code,
            week = Period(monday, today),
            last7 = Period(today.AddDays(-6), today),
            lastWeek = Period(previous, monday.AddDays(-1))
        };

        object Period(DateOnly from, DateOnly through)
        {
            var rows = readings.Select(member =>
            {
                var days = member.Days.Where(d => d.Date >= from && d.Date <= through).ToArray();
                return new StepRow(member.Name, days.Length == 0 ? null : days.Sum(d => d.Steps), days.Length, null, member.You);
            }).OrderByDescending(row => row.Steps).ThenBy(row => row.Name, StringComparer.OrdinalIgnoreCase).ToArray();
            for (var i = 0; i < rows.Length && rows[i].Steps != null; i++)
            {
                var tied = i > 0 && rows[i].Steps == rows[i - 1].Steps;
                rows[i] = rows[i] with { Rank = tied ? rows[i - 1].Rank : i + 1 };
            }
            return new { from, through, rows };
        }
    }
}
