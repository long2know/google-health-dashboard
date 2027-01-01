namespace HealthDashboard;

internal static class WorkoutMatching
{
    internal static string WorkoutType(string sport) => sport switch
    {
        "run" or "virtual_run" => "RUNNING",
        "treadmill_run" => "TREADMILL",
        "ride" or "commuting_ride" or "mixed_surface_ride" or "virtual_ride" => "BIKING",
        "indoor_ride" => "STATIONARY_BIKE",
        "gravel_ride" => "GRAVEL_BIKING",
        "mtb_ride" => "MOUNTAIN_BIKE",
        "ebike_ride" or "ebike_mountain_ride" => "ELECTRIC_BIKE",
        "walk" or "indoor_walk" => "WALKING",
        "hike" => "HIKING",
        "lap_swimming" => "SWIMMING_POOL",
        "open_water_swimming" => "SWIMMING_OPEN_WATER",
        "alpine_ski" => "DOWNHILL_SKI",
        "nordic_ski" => "CROSS_COUNTRY_SKI",
        "snowboard" => "SNOWBOARDING",
        "snow_shoeing" => "SNOWSHOEING",
        "jump_rope" => "JUMPING_ROPE",
        _ => sport.ToUpperInvariant()
    };

    internal static bool Matches(WorkoutSummary workout, string? sport, DateTimeOffset? start,
        double? elapsed, double? timer, double? meters)
    {
        if (workout.StartTime is not { } expected || start == null ||
            Math.Abs((start.Value - expected).TotalSeconds) > 90 || !Compatible(sport, workout))
            return false;

        var duration = workout.ElapsedSeconds is > 0 && elapsed is > 0
            ? Close(workout.ElapsedSeconds, elapsed, 20)
            : Close(workout.DurationSeconds, timer ?? elapsed, 20);
        var distance = Close(workout.DistanceMeters, meters, 50);
        return (duration == true || distance == true) && duration != false && distance != false;

        static bool? Close(double? expected, double? actual, double tolerance) =>
            expected is > 0 && actual is > 0
                ? Math.Abs(expected.Value - actual.Value) <= Math.Max(tolerance, expected.Value * .05) : null;
    }

    private static bool Compatible(string? sport, WorkoutSummary workout) => sport switch
    {
        "run" or "trail_run" or "virtual_run" or "track_run" or "treadmill_run" => workout.IsRun,
        "ride" or "gravel_ride" or "mtb_ride" or "virtual_ride" or "commuting_ride" or "indoor_ride" or
            "mixed_surface_ride" or "ebike_ride" or "ebike_mountain_ride" => workout.Type is "BIKING" or
            "OUTDOOR_BIKE" or "MOUNTAIN_BIKE" or "GRAVEL_BIKING" or "ELECTRIC_BIKE" or "STATIONARY_BIKE"
            or "TRACK_CYCLING" or "CYCLOCROSS" or "BIKEPACKING" or "SPINNING" or "SOULCYCLE",
        "walk" or "indoor_walk" => workout.Type is "WALKING" or "TREADMILL_WALK" or "STROLLER_WALK"
            or "INCLINE_WALK" or "DOG_WALKING" or "POWER_WALKING" or "RACE_WALKING" or "NORDIC_WALKING" or "WALK_WITH_WEIGHTS",
        "hike" => workout.Type == "HIKING",
        "swimming" => workout.Type is "SWIMMING" or "SWIMMING_OPEN_WATER" or "SWIMMING_POOL",
        "lap_swimming" => workout.Type is "SWIMMING" or "SWIMMING_POOL",
        "open_water_swimming" => workout.Type is "SWIMMING" or "SWIMMING_OPEN_WATER",
        "strength_training" => workout.Type is "STRENGTH_TRAINING" or "FUNCTIONAL_STRENGTH_TRAINING" or "WEIGHTS"
            or "WEIGHTLIFTING" or "WEIGHT_MACHINES" or "FREE_WEIGHTS" or "POWERLIFTING" or "OLYMPIC_WEIGHTLIFTING",
        "rowing" => workout.Type is "ROWING" or "ROWING_MACHINE",
        "alpine_ski" => workout.Type is "SKIING" or "DOWNHILL_SKI",
        "nordic_ski" => workout.Type == "CROSS_COUNTRY_SKI",
        "snowboard" => workout.Type == "SNOWBOARDING",
        "snow_shoeing" => workout.Type == "SNOWSHOEING",
        "jump_rope" => workout.Type == "JUMPING_ROPE",
        "pickleball" => workout.Type == "PICKELBALL",
        "yoga" or "tennis" or "table_tennis" or "hiit" or "crossfit" or "soccer" or "kayaking" or "sailing"
            or "padel" or "squash" or "racquetball" or "badminton" or "multisport"
            => sport.Equals(workout.Type, StringComparison.OrdinalIgnoreCase),
        _ => false
    };
}
