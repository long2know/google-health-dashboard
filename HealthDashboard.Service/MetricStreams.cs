using System.Globalization;
using System.Text.Json;

namespace HealthDashboard;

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
    internal const string SleepTemperatureType = "daily-sleep-temperature-derivations";
    private sealed record SleepTemperaturePoint(SkinTemperature DailySleepTemperatureDerivations);
    private sealed record SkinTemperature(CivilDate Date, JsonElement NightlyTemperatureCelsius,
        JsonElement BaselineTemperatureCelsius = default)
    {
        // ProtoJSON permits these strings for doubles. They cannot produce a temperature delta.
        private static double? Celsius(JsonElement field) => field.ValueKind switch
        {
            JsonValueKind.Null or JsonValueKind.Undefined => null,
            JsonValueKind.String when field.GetString() is "NaN" or "Infinity" or "-Infinity" => null,
            _ => Finite(field.Deserialize<double>(Json))
        };

        internal double? Delta() => Finite(Celsius(NightlyTemperatureCelsius) - Celsius(BaselineTemperatureCelsius));
    }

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

    private static string PointsUrl(string type, string field, DateOnly first, DateOnly end, bool reconcile)
    {
        var filter = FormattableString.Invariant($"{field} >= \"{first:yyyy-MM-dd}\" AND {field} < \"{end:yyyy-MM-dd}\"");
        var operation = reconcile ? "dataPoints:reconcile" : "dataPoints";
        return $"users/me/dataTypes/{type}/{operation}?filter={Uri.EscapeDataString(filter)}&pageSize=90";
    }

    private static string ReconciledUrl(string type, string field, DateOnly first, DateOnly end) =>
        PointsUrl(type, field, first, end, true);

    private static HttpRequestMessage GetPage(string url, string? token) =>
        new(HttpMethod.Get, token == null ? url : url + "&pageToken=" + Uri.EscapeDataString(token));

    private async Task<Func<HealthDay, HealthDay>> ReadSleepTemperaturesAsync(string token, DateOnly start,
        DateOnly end, CancellationToken ct)
    {
        const string dateField = "daily_sleep_temperature_derivations.date";
        const string fields = "&fields=nextPageToken,dataPoints(dailySleepTemperatureDerivations(date,nightlyTemperatureCelsius,baselineTemperatureCelsius))";
        var values = new Dictionary<DateOnly, double?>();
        var url = ReconciledUrl(SleepTemperatureType, dateField, start, end) + fields;
        await ReadPagesAsync<SleepTemperaturePoint>(token, page => GetPage(url, page), point =>
        {
            var reading = point.DailySleepTemperatureDerivations;
            var date = reading.Date.ToDateOnly();
            if (date < start || date >= end) return;
            values[date] = reading.Delta() ?? values.GetValueOrDefault(date);
        }, ct);

        // Ask for the source summaries only where reconciliation returned an unusable pair.
        // Never mix a baseline from one device with a temperature from another.
        foreach (var date in values.Where(pair => pair.Value == null).Select(pair => pair.Key).ToArray())
        {
            var candidates = new HashSet<double>();
            var list = PointsUrl(SleepTemperatureType, dateField, date, date.AddDays(1), false) + fields;
            await ReadPagesAsync<SleepTemperaturePoint>(token, page => GetPage(list, page), point =>
            {
                var reading = point.DailySleepTemperatureDerivations;
                if (reading.Date.ToDateOnly() == date && reading.Delta() is double delta) candidates.Add(delta);
            }, ct);
            if (candidates.Count == 1) values[date] = candidates.Single();
        }

        return day => values.TryGetValue(day.Date, out var delta) && delta == null
            ? day with { SkinTemperatureUnavailable = true }
            : day with { SkinTemperatureDelta = delta, SkinTemperatureUnavailable = false };
    }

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
        return day with { ActiveMinutes = active?.Length > 0 ? Finite(active.Sum()) : null };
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

    private async Task<Func<HealthDay, HealthDay>> ReadHeightAsync(string token, DateOnly first, DateOnly end, CancellationToken ct)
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
        return day => day with { HeightCm = Value(readings.GetValueOrDefault(day.Date)?.HeightMillimeters) / 10 };
    }

    internal static DateTimeOffset MidnightUtc(DateOnly day, TimeZoneInfo zone)
    {
        var midnight = day.ToDateTime(TimeOnly.MinValue);
        while (zone.IsInvalidTime(midnight)) midnight = midnight.AddMinutes(1);
        return zone.IsAmbiguousTime(midnight)
            ? new DateTimeOffset(midnight, zone.GetAmbiguousTimeOffsets(midnight).Max()).ToUniversalTime()
            : new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(midnight, zone));
    }

    private async Task<Func<HealthDay, HealthDay>> ReadHoursAsync(string token, string type, DateOnly first, DateOnly end,
        TimeZoneInfo zone, CancellationToken ct)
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
                    series[local.Hour] = prior == null ? n : Finite(pulse ? (prior + n) / 2 : prior + n);
                }, ct);
        }
        return day =>
        {
            var values = buckets.GetValueOrDefault(day.Date);
            return pulse ? day with { HourlyBpm = values } : day with { HourlySteps = values };
        };
    }
}
