using System.Globalization;

namespace GoogleHealthDashboard;

internal sealed partial class GoogleHealthClient
{
    private sealed record Energy(double? KcalSum = null);
    private sealed record Elevation(double? GainMillimetersSum = null);
    private sealed record Active(ActiveLevel[]? ActiveMinutesRollupByActivityLevel = null);
    private sealed record ActiveLevel(string ActivityLevel, double? ActiveMinutesSum = null);
    private sealed record Inactive(string? DurationSum = null);
    private sealed record ZoneSummary(ZoneTime[]? TimeInHeartRateZones = null);
    private sealed record ZoneTime(string HeartRateZone, string? Duration = null);
    private sealed record Pulse(double? BeatsPerMinuteMin = null, double? BeatsPerMinuteMax = null, double? BeatsPerMinuteAvg = null);
    private sealed record Weight(double? WeightGramsAvg = null);
    private sealed record Fat(double? BodyFatPercentageAvg = null);
    private sealed record Glucose(double? BloodGlucoseMilligramsPerDeciliterAvg = null);
    private sealed record CoreTemp(double? TemperatureCelsiusAvg = null);
    private sealed record Food(Energy? Energy = null, Grams? TotalCarbohydrate = null, Grams? TotalFat = null, NutrientAmount[]? Nutrients = null);
    private sealed record NutrientAmount(string Nutrient, Grams? Quantity = null);
    private sealed record Grams(double? GramsSum = null);
    private sealed record Hydration(Water? AmountConsumed = null);
    private sealed record Water(double? MillilitersSum = null);
    private sealed record Breathing(CivilDate Date, double? BreathsPerMinute = null);
    private sealed record Oxygen(CivilDate Date, double? AveragePercentage = null);
    private sealed record SkinTemperature(CivilDate Date, double? NightlyTemperatureCelsius = null, double? BaselineTemperatureCelsius = null);
    private sealed record Fitness(CivilDate Date, double? Vo2Max = null, string? CardioFitnessLevel = null);
    private sealed record HeartZones(CivilDate Date, HeartZone[]? HeartRateZones = null);
    private sealed record Hour(DateTimeOffset StartTime, StepSum? Steps = null, Pulse? HeartRate = null);
    private sealed record HeightPoint(HeightValue Height);
    private sealed record HeightValue(SampleClock SampleTime, double HeightMillimeters);
    private sealed record SampleClock(CivilTime CivilTime, DateTimeOffset PhysicalTime);

    private static IEnumerable<(DateOnly First, DateOnly Until)> Windows(DateOnly first, DateOnly end, int limit)
    {
        while (first < end)
        {
            var until = DateOnly.FromDayNumber(Math.Min(first.DayNumber + limit, end.DayNumber));
            yield return (first, until);
            first = until;
        }
    }

    private static string ReconciledUrl(string type, string field, DateOnly first, DateOnly end)
    {
        var filter = FormattableString.Invariant($"{field} >= \"{first:yyyy-MM-dd}\" AND {field} < \"{end:yyyy-MM-dd}\"");
        return $"users/me/dataTypes/{type}/dataPoints:reconcile?filter={Uri.EscapeDataString(filter)}&pageSize=90";
    }

    private static HttpRequestMessage GetPage(string url, string? token) =>
        new(HttpMethod.Get, token == null ? url : url + "&pageToken=" + Uri.EscapeDataString(token));

    private static double? DurationMinutes(string? duration)
    {
        if (duration == null) return null;
        if (!duration.EndsWith('s') || !double.TryParse(duration.AsSpan(..^1), NumberStyles.AllowDecimalPoint,
                CultureInfo.InvariantCulture, out var seconds)) throw InvalidResponse();
        return Value(seconds) / 60;
    }

    private static HealthDay SetActiveMinutes(HealthDay day, Rollup? point)
    {
        var levels = point?.ActiveMinutes?.ActiveMinutesRollupByActivityLevel;
        var active = levels?.Where(l => l.ActivityLevel is "MODERATE" or "VIGOROUS" && l.ActiveMinutesSum.HasValue)
            .Select(l => Value(l.ActiveMinutesSum)!.Value).ToArray();
        return day with { ActiveMinutes = active?.Length > 0 ? active.Sum() : null };
    }

    private static HealthDay SetZones(HealthDay day, Rollup? point)
    {
        double? Zone(string name) => DurationMinutes(point?.TimeInHeartRateZone?.TimeInHeartRateZones?
            .FirstOrDefault(z => z.HeartRateZone == name)?.Duration);
        return day with
        {
            LightZoneMinutes = Zone("LIGHT"),
            ModerateMinutes = Zone("MODERATE"),
            VigorousMinutes = Zone("VIGOROUS"),
            PeakMinutes = Zone("PEAK")
        };
    }

    private static HealthDay SetNutrition(HealthDay day, Rollup? point)
    {
        var food = point?.NutritionLog;
        double? Amount(string name) => Value(food?.Nutrients?.FirstOrDefault(n => n.Nutrient == name)?.Quantity?.GramsSum);
        return day with
        {
            FoodCalories = Value(food?.Energy?.KcalSum),
            FatGrams = Value(food?.TotalFat?.GramsSum),
            CarbsGrams = Value(food?.TotalCarbohydrate?.GramsSum) ?? Amount("CARBOHYDRATES"),
            ProteinGrams = Amount("PROTEIN"),
            FiberGrams = Amount("DIETARY_FIBER")
        };
    }

    private async Task ReadHeightAsync(string token, DateOnly first, DateOnly end, HealthDay[] days, CancellationToken ct)
    {
        var readings = new Dictionary<DateOnly, HeightValue>();
        var url = ReconciledUrl("height", "height.sample_time.civil_time", first, end)
            + "&fields=nextPageToken,dataPoints(height(heightMillimeters,sampleTime(civilTime,physicalTime)))";
        await ReadPagesAsync<HeightPoint>(token, page => GetPage(url, page), point =>
        {
            var height = point.Height;
            var day = height.SampleTime.CivilTime.Date.ToDateOnly();
            if (!readings.TryGetValue(day, out var prior) || height.SampleTime.PhysicalTime > prior.SampleTime.PhysicalTime)
                readings[day] = height;
        }, ct);
        for (var i = 0; i < days.Length; i++)
            days[i] = days[i] with { HeightCm = Value(readings.GetValueOrDefault(days[i].Date)?.HeightMillimeters) / 10 };
    }

    private static DateTimeOffset MidnightUtc(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(1);
        return zone.IsAmbiguousTime(midnight)
            ? new DateTimeOffset(midnight, zone.GetAmbiguousTimeOffsets(midnight).Max()).ToUniversalTime()
            : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(midnight, zone));
    }

    private async Task ReadHoursAsync(string token, string type, DateOnly first, DateOnly end, TimeZoneInfo zone,
        HealthDay[] days, CancellationToken ct)
    {
        var pulse = type == "heart-rate";
        var buckets = new Dictionary<DateOnly, double?[]>();
        // A fall-back window can be 337 hours, just over Google's 14-day heart-rate cap.
        foreach (var (from, until) in Windows(first, end, pulse ? 13 : 58))
        {
            var range = new { startTime = MidnightUtc(from, zone), endTime = MidnightUtc(until, zone) };
            await ReadPagesAsync<Hour>(token, pageToken =>
                new HttpRequestMessage(HttpMethod.Post, $"users/me/dataTypes/{type}/dataPoints:rollUp")
                {
                    Content = JsonContent.Create(new { range, windowSize = "3600s", pageSize = 1440, pageToken }, options: Json)
                }, sample =>
                {
                    var local = TimeZoneInfo.ConvertTime(sample.StartTime, zone);
                    var date = DateOnly.FromDateTime(local.DateTime);
                    var n = Value(pulse ? sample.HeartRate?.BeatsPerMinuteAvg : sample.Steps?.CountSum);
                    if (date < from || date >= until || !n.HasValue) return;
                    if (!buckets.TryGetValue(date, out var series))
                        buckets[date] = series = new double?[24];
                    var prior = series[local.Hour];
                    series[local.Hour] = prior == null ? n : pulse ? (prior + n) / 2 : prior + n;
                }, ct);
        }
        for (var i = 0; i < days.Length; i++)
        {
            var values = buckets.GetValueOrDefault(days[i].Date);
            days[i] = pulse ? days[i] with { HourlyBpm = values } : days[i] with { HourlySteps = values };
        }
    }
}
