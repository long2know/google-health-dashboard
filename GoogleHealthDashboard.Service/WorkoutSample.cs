namespace GoogleHealthDashboard;

internal sealed record WorkoutSample(
    double Seconds, double? DistanceMeters = null, double? ElevationMeters = null, double? Bpm = null,
    double? SpeedMps = null, double? Cadence = null, double? PowerWatts = null, double? TemperatureCelsius = null,
    double? Latitude = null, double? Longitude = null);
