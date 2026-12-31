namespace HealthDashboard;

internal sealed record WithingsSegment(int? Position, string Metric, double Kg);

internal sealed record WithingsDetails(IReadOnlyDictionary<string, double> Values,
    WithingsSegment[] Segments, string? Model, int? Attribution);

internal static class WithingsMetrics
{
    // Measure/Getmeas uses SI values scaled by 10^unit. Device scores are never inferred.
    internal static readonly IReadOnlyDictionary<int, string> Fields = new Dictionary<int, string>
    {
        [1] = "weightKg", [4] = "heightCm", [5] = "fatFreeMassKg", [6] = "bodyFatPercent",
        [8] = "fatMassKg", [9] = "diastolic", [10] = "systolic", [11] = "withingsPulse",
        [12] = "withingsTemperature", [54] = "withingsOxygen", [71] = "withingsBodyTemperature",
        [73] = "withingsSkinTemperature", [76] = "muscleMassKg", [77] = "bodyWaterKg",
        [88] = "boneMassKg", [91] = "pulseWaveVelocity", [123] = "withingsVo2Max",
        [155] = "vascularAge", [158] = "leftFootNerveHealth", [159] = "rightFootNerveHealth",
        [167] = "nerveHealthScore", [168] = "extracellularWaterKg",
        [169] = "intracellularWaterKg", [170] = "visceralFatIndex",
        [173] = "fatFreeMassKg", [174] = "fatMassKg", [175] = "muscleMassKg",
        [182] = "withingsGlucose", [196] = "nerveResponseScore", [226] = "basalMetabolicRate", [227] = "metabolicAge",
        [229] = "skinConductance"
    };

    internal static readonly string Types = string.Join(',', Fields.Keys);
    // The Body Scan guide lists 158/159, but they are missing from Getmeas' general filter list.
    internal static readonly string StandardTypes = string.Join(',', Fields.Keys.Where(type => type is not (158 or 159)));
    internal const string CoreTypes = "1,4,5,6,8,9,10,11,12,71,73,76,77,88";

    internal static bool Valid(int type, double value) => double.IsFinite(value) && type switch
    {
        6 or 54 or 158 or 159 or 167 or 196 => value is >= 0 and <= 100,
        170 or 229 => value >= 0,
        4 => value is > 0 and <= 3,
        _ => value > 0
    };
}
