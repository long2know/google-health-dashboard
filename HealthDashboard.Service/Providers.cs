using System.Text.Json.Serialization;

namespace HealthDashboard;

internal sealed record ProviderSelection(string Primary, string Workouts, Guid Revision)
{
    internal const string Google = "google";
    internal sealed record Option(string Id, string Name, bool Available);
    internal static readonly Option[] PrimaryOptions =
    [
        new(Google, "Google Health", true),
        new("oura", "Oura", false),
        new("apple", "Apple Health / Fitness", false),
        new("samsung", "Samsung Health", false)
    ];
}

internal sealed partial class HealthAccounts
{
    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    internal sealed record ProviderRequest(string Primary, string Workouts);

    internal async Task<IResult> SelectProvidersAsync(string owner, ProviderRequest request, SyncWorker worker, CancellationToken ct)
    {
        if (!ProviderSelection.PrimaryOptions.Any(p => p.Available && p.Id == request.Primary) ||
            request.Workouts is not ("none" or "endurain" or "strava"))
            return Results.BadRequest(new { error = "Choose an available health provider and workout source." });
        var gate = Gate(owner);
        await gate.WaitAsync(ct);
        try
        {
            if (store.ReadMetadata(owner) is not { } account) return Results.Unauthorized();
            if (account.WorkoutProvider != request.Workouts && worker.State(owner).Endurain)
                return Results.Conflict(new { error = "Finish or stop the Endurain import before switching sources." });
            store.SaveMetadata(owner, account with
            {
                Providers = new(request.Primary, request.Workouts, Guid.NewGuid()),
                // A switch must not silently re-enable a previously issued delivery key.
                Strava = account.Strava is { } history && request.Workouts != "strava" ? history with { InboxId = null } : account.Strava
            });
            return Results.NoContent();
        }
        finally { gate.Release(); }
    }

    private object? StravaView(HealthAccount? account, WorkoutLog? log)
    {
        if (account?.WorkoutProvider != "strava") return null;
        return new
        {
            imported = account.StravaWorkouts.Count,
            matched = log?.Matched ?? 0,
            lastImportedAt = account.Strava?.LastImportedAt,
            lastImportCount = account.Strava?.LastImportCount ?? 0,
            inboxUrl = settings.Origin + settings.Mount + StravaEndpoints.Inbox,
            receiving = account.Strava?.InboxId != null
        };
    }
}
