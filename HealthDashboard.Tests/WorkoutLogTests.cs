namespace HealthDashboard.Tests;

public sealed class WorkoutLogTests
{
    private static readonly DateOnly Today = new(2026, 12, 31);
    private static readonly DateTimeOffset Start = new(2026, 12, 30, 23, 59, 40, TimeSpan.Zero);
    private const string Site = "https://fitness.example.org";
    private const string Strava = "https://www.strava.com/activities/9007199254740993";

    private static WorkoutSummary Run(string id, int offset = 0) => new("RUNNING", 1439, null, 900, 3020,
        null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null)
    {
        Id = id, StartTime = Start.AddSeconds(offset)
    };

    private static EndurainSession Import()
    {
        var id = Guid.NewGuid();
        return new(id, Today, "run", Run($"endurain:{id:D}", 55) with
        {
            StartMinute = 0, DistanceMeters = 3000, AverageBpm = 145, MaxBpm = 172, Calories = 187
        }, "Evening run", Strava);
    }

    private static WorkoutLog Log(WorkoutSummary[] google, EndurainSession[] imported, Dictionary<string, WorkoutLinks>? links = null)
    {
        var day = new HealthDay(Today.AddDays(-1), Steps: 3022, DistanceMeters: 6901)
            { Workouts = google, TotalCalories = 1789, ActiveCalories = 381 };
        var account = new HealthAccount(new("access", "refresh", Start, [GoogleScopes.Activity]), "alex@example.test",
            "UTC", [day], WorkoutLinks: links, Endurain: new(Site, "sample"), EndurainSync: new(Guid.NewGuid(), []))
            { ImportedActivities = imported };
        return WorkoutLog.Build(account, Today.AddDays(-89), Today);
    }

    [Fact]
    public void NearMidnightMatchCountsOnceAndDoesNotInflateDailyGoogleTotals()
    {
        var session = Import();
        var log = Log([Run("11")], [session]);
        var day = Assert.Single(log.Days);
        Assert.Equal(Today.AddDays(-1), day.Date);
        var run = Assert.Single(day.Workouts!);
        Assert.Equal("both", run.Source);
        Assert.Equal("automatic", run.Match);
        Assert.Equal(session, log.Details["11"]);
        Assert.Equal(3020, day.WorkoutDistanceMeters);
        Assert.Equal(3020, day.RunningDistanceMeters);
        Assert.Equal(145, run.AverageBpm);
        Assert.Equal(172, run.MaxBpm);
        Assert.Equal(187, day.WorkoutCalories);
        Assert.Equal((3022d, 6901d, 1789d, 381d), (day.Steps, day.DistanceMeters, day.TotalCalories, day.ActiveCalories));
    }

    [Fact]
    public void MatchedHeartHighlightsKeepBothSourceAveragesAndTheActivityPeak()
    {
        var log = Log([Run("11") with { AverageBpm = 142 }], [Import()]);
        var workout = Assert.Single(Assert.Single(log.Days).Workouts!);
        Assert.Equal(142, workout.AverageBpm);
        Assert.Equal(145, workout.EndurainAverageBpm);
        Assert.Equal(172, workout.MaxBpm);
    }

    [Fact]
    public void AnAmbiguousPartnerCannotBeClaimedByAnotherWorkoutsOnlyCandidate()
    {
        var one = Import();
        var two = Import();
        two = two with { Workout = two.Workout with { StartTime = Start.AddSeconds(165) } };
        // The first Google run could be one; the second could be one or two.
        var log = Log([Run("11"), Run("22", 100)], [one, two]);
        Assert.Equal(0, log.Matched);
        Assert.Equal(4, log.Days.Sum(day => day.WorkoutCount));
    }

    [Fact]
    public void AUniqueMatchIsRequiredOnBothSidesAndExplicitLinksWinBeforeTimeMatching()
    {
        var one = Import();
        var two = Import();
        var runs = new[] { Run("11"), Run("22", 30) };
        Assert.Equal(0, Log(runs, [one]).Matched);
        Assert.Equal(0, Log([runs[0]], [one, two]).Matched);
        Assert.Equal(0, Log([runs[0]], [one, two], new() { ["11"] = new(Strava, null) }).Matched);
        var url = $"{Site}/activity/{one.Id:D}";
        var linked = Log(runs, [one, two], new() { ["11"] = new(null, url) });
        Assert.Equal(2, linked.Matched);
        Assert.Equal(one, linked.Details["11"]);
        Assert.Equal(two, linked.Details["22"]);
        var conflict = Log(runs, [one], new() { ["11"] = new(null, url), ["22"] = new(null, url) });
        Assert.Equal(0, conflict.Matched);
        Assert.Equal(3, conflict.Days.Sum(day => day.WorkoutCount));
        Assert.Equal(0, Log([runs[0]], [one], new() { ["11"] = new(null, null, true) }).Matched);
        Assert.Equal(0, Log([runs[0]], [one], new() { ["11"] = new(null, $"https://unrelated.example/activity/{one.Id:D}") }).Matched);
    }
}
