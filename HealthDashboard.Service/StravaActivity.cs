namespace HealthDashboard;

internal sealed record StravaActivity(string Id, string Name, string Sport, DateTimeOffset Start,
    double? DistanceMeters = null, double? MovingSeconds = null, double? ElapsedSeconds = null,
    double? ElevationGainMeters = null, double? AverageBpm = null, double? MaxBpm = null,
    double? Calories = null, bool Trainer = false)
{
    internal static bool ValidId(string? id) =>
        id is { Length: >= 1 and <= 24 } && id[0] != '0' && id.All(char.IsAsciiDigit);

    // A delivery may carry only the core fields of an earlier, more detailed CSV export.
    internal StravaActivity WithFallback(StravaActivity saved) => this with
    {
        DistanceMeters = DistanceMeters ?? saved.DistanceMeters,
        MovingSeconds = MovingSeconds ?? saved.MovingSeconds,
        ElapsedSeconds = ElapsedSeconds ?? saved.ElapsedSeconds,
        ElevationGainMeters = ElevationGainMeters ?? saved.ElevationGainMeters,
        AverageBpm = AverageBpm ?? saved.AverageBpm,
        MaxBpm = MaxBpm ?? saved.MaxBpm,
        Calories = Calories ?? saved.Calories
    };

    internal ImportedWorkout ToWorkout(TimeZoneInfo zone)
    {
        var local = TimeZoneInfo.ConvertTime(Start, zone);
        var sport = new string(Sport.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray()) switch
        {
            "run" or "running" => Trainer ? "treadmill_run" : "run",
            "trailrun" => "trail_run",
            "virtualrun" => "virtual_run",
            "treadmill" or "treadmillrun" => "treadmill_run",
            "ride" or "cycling" => Trainer ? "indoor_ride" : "ride",
            "virtualride" => "virtual_ride",
            "gravelride" => "gravel_ride",
            "mountainbikeride" => "mtb_ride",
            "ebikeride" or "emountainbikeride" => "ebike_ride",
            "swim" or "swimming" => "swimming",
            "weighttraining" or "strengthtraining" => "strength_training",
            "alpineski" => "alpine_ski",
            "nordicski" => "nordic_ski",
            "snowshoe" => "snow_shoeing",
            "jumprope" => "jump_rope",
            "highintensityintervaltraining" => "hiit",
            "tabletennis" => "table_tennis",
            var other => other
        };
        var workout = new WorkoutSummary(WorkoutMatching.WorkoutType(sport), local.Hour * 60 + local.Minute,
            MovingSeconds, ElapsedSeconds, DistanceMeters, Calories, AverageBpm, null, ElevationGainMeters,
            null, null, null, null, null, null, null, null, null, null, null, null, null, null)
        {
            Id = $"strava:{Id}", StartTime = Start.ToUniversalTime(), MaxBpm = MaxBpm
        };
        return new(DateOnly.FromDateTime(local.DateTime), sport, workout, Name,
            new($"https://www.strava.com/activities/{Id}", null));
    }

    internal bool Valid(DateOnly today, TimeZoneInfo zone)
    {
        static bool Between(double? number, int min, int max) => number == null || number >= min && number <= max;
        var day = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(Start, zone).DateTime);
        return ValidId(Id) && Name is { Length: > 0 and <= 500 } &&
            !string.IsNullOrWhiteSpace(Name) && !Name.Any(char.IsControl) &&
            Sport is { Length: > 0 and <= 120 } && Sport.Any(char.IsAsciiLetter) && !Sport.Any(char.IsControl) &&
            day >= new DateOnly(1970, 1, 1) && day <= today &&
            Between(DistanceMeters, 0, 50_000_000) && Between(MovingSeconds, 0, 1_209_600) &&
            Between(ElapsedSeconds, 0, 1_209_600) && Between(ElevationGainMeters, 0, 1_000_000) &&
            Between(AverageBpm, 1, 254) && Between(MaxBpm, 1, 254) && Between(Calories, 0, 1_000_000);
    }
}
