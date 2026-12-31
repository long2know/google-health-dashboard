namespace HealthDashboard;

internal sealed record DashboardLayout(
    Dictionary<string, string[]> Panels, string Primary, double Target,
    int FirstHour, int LastHour, int SleepTarget, double? FoodTarget, double? HeightCm,
    string[]? WorkoutViews = null, string? EndurainBaseUrl = null, bool WorkoutMiles = false,
    bool PreviewRoutes = false, bool WorkoutStreets = false, int? WeeklyCardioTarget = null, int BodyTrendDays = 7)
{
    internal bool IsValid()
    {
        if (Primary is not ("steps" or "activeZoneMinutes" or "distanceMeters" or "floors" or "activeMinutes" or
            "activeCalories" or "mainSleepMinutes" or "waterMl" or "workoutMinutes") ||
            Target is <= 0 or > 1_000_000 || !double.IsFinite(Target) || FirstHour is < 0 or > 23 ||
            LastHour <= FirstHour || LastHour > 24 || SleepTarget is < 1 or > 1440 ||
            FoodTarget is <= 0 or > 100_000 || HeightCm is <= 0 or > 300 ||
            WeeklyCardioTarget is <= 0 or > 100_000 || BodyTrendDays is not (0 or 7 or 14 or 30) || Panels is not { Count: <= 4 })
            return false;
        if (WorkoutViews is { } views && (views.Length > 3 || views.Distinct().Count() != views.Length ||
            !views.All(view => view is "today" or "sleep" or "health")))
            return false;
        if (EndurainBaseUrl != null && !WorkoutLinks.IsEndurainAddress(EndurainBaseUrl)) return false;
        return Panels.All(entry => entry.Key is "today" or "fitness" or "sleep" or "health" &&
            entry.Value is { Length: > 0 and <= 80 } keys && keys.Distinct().Count() == keys.Length &&
            keys.All(key => key is { Length: > 0 and <= 40 } && key.All(char.IsAsciiLetterOrDigit)));
    }
}

internal sealed record AndroidReadings(DateOnly Date, Dictionary<string, double> Values)
{
    internal bool IsValid()
    {
        if (Values == null || !Values.All(pair => double.IsFinite(pair.Value) && pair.Value >= 0 && pair.Key switch
        {
            "readiness" or "sleepScore" => pair.Value <= 100 && double.IsInteger(pair.Value),
            "cardioEfficiency" or "cardioResponsiveness" => pair.Value <= 100,
            "heartAge" => pair.Value is > 0 and <= 150 && double.IsInteger(pair.Value),
            "cardioLoad" or "workoutLoad" or "weeklyLoadMin" or "weeklyLoadMax" => pair.Value <= 100000,
            "sleepNeedMinutes" => pair.Value <= 1440,
            "sleepDebtMinutes" => pair.Value <= 43200,
            "bodyResponses" or "cyclingCadence" or "waistCm" or "boneMassKg" or "bodyWaterKg" => pair.Value <= 1000,
            "systolic" or "diastolic" => pair.Value is > 0 and <= 500,
            _ => false
        })) return false;
        return Values.ContainsKey("systolic") == Values.ContainsKey("diastolic") &&
            (!Values.TryGetValue("weeklyLoadMin", out var min) || !Values.TryGetValue("weeklyLoadMax", out var max) || min <= max)
            && (!Values.TryGetValue("workoutLoad", out var workout) || !Values.TryGetValue("cardioLoad", out var total) || workout <= total);
    }
}
