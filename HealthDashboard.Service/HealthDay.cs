using System.Text.Json.Serialization;

namespace HealthDashboard;

internal sealed partial record HealthDay(
    DateOnly Date,
    double? Steps = null,
    double? DistanceMeters = null,
    double? ActiveZoneMinutes = null,
    double? SleepMinutes = null,
    double? RestingBpm = null,
    double? HrvMs = null)
{
    public double? Floors { get; init; }
    public double? ElevationMeters { get; init; }
    public double? TotalCalories { get; init; }
    public double? ActiveCalories { get; init; }
    public double? ActiveMinutes { get; init; }
    public double? SedentaryMinutes { get; init; }
    public double? Vo2Max { get; init; }
    public string? CardioFitnessLevel { get; init; }
    public HeartZone[]? HeartZones { get; init; }
    public double?[]? HourlySteps { get; init; }
    public double?[]? HourlyBpm { get; init; }
    public double? ModerateMinutes { get; init; }
    public double? VigorousMinutes { get; init; }
    public double? PeakMinutes { get; init; }
    public double? LightZoneMinutes { get; init; }
    public double? AverageBpm { get; init; }
    public double? MinBpm { get; init; }
    public double? MaxBpm { get; init; }
    public double? OxygenPercent { get; init; }
    public double? RespiratoryRate { get; init; }
    public double? SkinTemperatureDelta { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SkinTemperatureUnavailable { get; init; }
    public double? TemperatureCelsius { get; init; }
    public double? WeightKg { get; init; }
    public double? BodyFatPercent { get; init; }
    public double? GlucoseMgDl { get; init; }
    public double? HeightCm { get; init; }
    public double? FoodCalories { get; init; }
    public Dictionary<string, double>? MealCalories { get; init; }
    public double? CarbsGrams { get; init; }
    public double? FatGrams { get; init; }
    public double? ProteinGrams { get; init; }
    public double? FiberGrams { get; init; }
    public double? WaterMl { get; init; }
    public double? MindfulMinutes { get; init; }
    public double? EcgCount { get; init; }
    public double? IrregularRhythmCount { get; init; }
}

internal sealed record HeartZone(string HeartRateZoneType, int MinBeatsPerMinute, int MaxBeatsPerMinute);

internal static class GoogleScopes
{
    private const string Prefix = "https://www.googleapis.com/auth/googlehealth.";
    internal const string Activity = Prefix + "activity_and_fitness.readonly";
    internal const string Location = Prefix + "location.readonly";
    internal const string Sleep = Prefix + "sleep.readonly";
    internal const string Metrics = Prefix + "health_metrics_and_measurements.readonly";
    internal const string Nutrition = Prefix + "nutrition.readonly";
    internal const string Mindfulness = Prefix + "mindfulness.readonly";
    internal const string Ecg = Prefix + "ecg.readonly";
    internal const string Rhythm = Prefix + "irn.readonly";
    internal static readonly string[] Standard = [Activity, Sleep, Metrics];

    internal static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        [Activity] = "activity",
        [Location] = "location",
        [Sleep] = "sleep",
        [Metrics] = "metrics",
        [Nutrition] = "nutrition",
        [Mindfulness] = "mindfulness",
        [Ecg] = "ecg",
        [Rhythm] = "rhythm"
    };
}
