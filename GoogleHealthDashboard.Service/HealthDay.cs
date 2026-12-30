namespace GoogleHealthDashboard;

internal sealed record HealthDay(
    DateOnly Date,
    double? Steps = null,
    double? DistanceMeters = null,
    double? ActiveZoneMinutes = null,
    double? SleepMinutes = null,
    double? RestingBpm = null,
    double? HrvMs = null);

internal static class GoogleScopes
{
    private const string Prefix = "https://www.googleapis.com/auth/googlehealth.";
    internal const string Activity = Prefix + "activity_and_fitness.readonly";
    internal const string Sleep = Prefix + "sleep.readonly";
    internal const string Metrics = Prefix + "health_metrics_and_measurements.readonly";

    internal static readonly Dictionary<string, string> Names = new(StringComparer.Ordinal)
    {
        [Activity] = "activity",
        [Sleep] = "sleep",
        [Metrics] = "metrics"
    };
}
