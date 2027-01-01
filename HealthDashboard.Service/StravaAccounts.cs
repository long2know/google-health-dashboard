using Microsoft.AspNetCore.DataProtection;

namespace HealthDashboard;

internal sealed partial class HealthAccounts
{
    internal bool ReceivesStrava(string owner, Guid inbox) => store.ReadMetadata(owner) is
        { WorkoutProvider: "strava", Strava.InboxId: { } id } account && id == inbox && settings.Allows(account.Email);

    internal async Task<IResult> ChangeStravaAsync(string owner, string action, IDataProtector protector, CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            if (store.ReadMetadata(owner) is not { Providers: { Workouts: "strava" } providers } account)
                return ChooseStrava();
            var next = account with { Providers = providers with { Revision = Guid.NewGuid() } };
            if (action == "clear")
            {
                store.ClearStrava(owner, next);
                return Results.NoContent();
            }
            var history = account.Strava ?? new StravaHistory(Guid.NewGuid());
            Guid? inbox = action == "issue" ? Guid.NewGuid() : null;
            var token = inbox == null ? null : protector.Protect($"{owner}:{inbox:N}");
            store.SaveMetadata(owner, next with { Strava = history with { InboxId = inbox } });
            return token == null ? Results.NoContent() : Results.Ok(new { token });
        }
        finally { gate.Release(); }
    }

    private static IResult ChooseStrava() =>
        Results.Conflict(new { error = "Choose Strava as your workout source in Profile first." });

    internal async Task<IResult> ImportStravaAsync(string owner, Guid? inbox, IReadOnlyList<StravaActivity> rows,
        CancellationToken ct)
    {
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            var account = store.ReadMetadata(owner);
            // Recheck after reading the upload: a key can be revoked while a request is in flight.
            if (account == null || !settings.Allows(account.Email) ||
                inbox != null && account.Strava?.InboxId != inbox) return Results.Unauthorized();
            if (account.Providers is not { Workouts: "strava" } providers) return ChooseStrava();
            if (rows.Count == 0) return inbox != null ? Results.NoContent() :
                Results.BadRequest(new { error = "The file contains no workouts." });

            var today = Today(account.TimeZone);
            var zone = TimeZoneInfo.FindSystemTimeZoneById(account.TimeZone);
            var unique = new Dictionary<string, StravaActivity>(StringComparer.Ordinal);
            foreach (var activity in rows)
            {
                if (!activity.Valid(today, zone) || !unique.TryAdd(activity.Id, activity) && unique[activity.Id] != activity)
                    return Results.BadRequest(new { error = "Invalid workout or conflicting Strava ID. No workouts were changed." });
            }
            var history = account.Strava ?? new StravaHistory(Guid.NewGuid());
            store.ImportStrava(owner, account with
            {
                Providers = providers with { Revision = Guid.NewGuid() },
                Strava = history with { LastImportedAt = clock.GetUtcNow(), LastImportCount = unique.Count }
            }, unique.Values, ct);
            return Results.NoContent();
        }
        finally { gate.Release(); }
    }
}
