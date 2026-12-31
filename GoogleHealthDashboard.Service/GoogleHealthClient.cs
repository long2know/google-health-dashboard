using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GoogleHealthDashboard;

internal sealed class HealthRead
{
    internal List<HealthDay> Days { get; } = [];
    internal List<GoogleHealthAccessException> Denied { get; } = [];
    internal int Completed { get; set; }
}

internal sealed partial class GoogleHealthClient(HttpClient http)
{
    private const int WindowDays = 90;
    private const int MaxPages = 100;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        AllowDuplicateProperties = false,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    internal string Operation { get; private set; } = "Google Health";

    internal async Task<HealthRead> ReadAsync(string accessToken, IReadOnlySet<string> scopes,
        DateOnly from, DateOnly through, CancellationToken ct, IReadOnlyList<HealthDay>? cached = null, TimeZoneInfo? zone = null)
    {
        ct.ThrowIfCancellationRequested();
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        ArgumentOutOfRangeException.ThrowIfLessThan(through, from);
        var end = through.AddDays(1);
        var result = new HealthRead();
        var previous = cached?.ToDictionary(d => d.Date);
        while (from < end)
        {
            var until = DateOnly.FromDayNumber(Math.Min(from.DayNumber + WindowDays, end.DayNumber));
            await ReadWindowAsync(accessToken, scopes, from, until, result, previous, zone ?? TimeZoneInfo.Utc, started, ct);
            from = until;
        }
        return result;
    }

    private async Task ReadWindowAsync(string accessToken, IReadOnlySet<string> scopes, DateOnly start, DateOnly end,
        HealthRead result, IReadOnlyDictionary<DateOnly, HealthDay>? previous, TimeZoneInfo zone, long started, CancellationToken ct)
    {
        var days = Enumerable.Range(0, end.DayNumber - start.DayNumber)
            .Select(i => start.AddDays(i)).Select(date => previous?.GetValueOrDefault(date) ?? new HealthDay(date)).ToArray();

        // Publish a stream only after all its windows and pages have succeeded.
        async Task Stream(string type, Func<HealthDay[], Task> read, bool supplemental = false)
        {
            Operation = type;
            var staged = days.ToArray();
            try
            {
                await read(staged);
                days = staged;
                result.Completed++;
            }
            catch (GoogleHealthAccessException e) when (!e.Global || supplemental && e.Reason == "API_PRIVATE_PREVIEW_ACCESS_DENIED")
            {
                result.Denied.Add(e);
            }
            catch (HttpRequestException e) when (supplemental && e is not GoogleHealthAccessException &&
                e.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            {
                result.Denied.Add(new GoogleHealthAccessException(e.StatusCode.Value, type, "UNAVAILABLE_STREAM"));
            }
            catch (Exception e) when (supplemental && e is JsonException or InvalidDataException)
            {
                result.Denied.Add(new GoogleHealthAccessException(HttpStatusCode.OK, type, "INVALID_RESPONSE"));
            }
        }

        if (scopes.Contains(GoogleScopes.Activity))
        {
            await RollUp("steps", (day, p) => day with { Steps = Value(p?.Steps?.CountSum) });
            await RollUp("distance", (day, p) => day with { DistanceMeters = Value(p?.Distance?.MillimetersSum) / 1000 });
            await RollUp("active-zone-minutes", (day, p) => day with { ActiveZoneMinutes = p?.ActiveZoneMinutes?.Total() });
            await RollUp("floors", (d, p) => d with { Floors = Value(p?.Floors?.CountSum) });
            await RollUp("altitude", (d, p) => d with { ElevationMeters = p?.Altitude?.GainMillimetersSum / 1000 });
            await RollUp("total-calories", (d, p) => d with { TotalCalories = Value(p?.TotalCalories?.KcalSum) }, 14);
            await RollUp("active-energy-burned", (d, p) => d with { ActiveCalories = Value(p?.ActiveEnergyBurned?.KcalSum) });
            await RollUp("active-minutes", SetActiveMinutes, 14);
            await RollUp("sedentary-period", (d, p) => d with { SedentaryMinutes = DurationMinutes(p?.SedentaryPeriod?.DurationSum) });
            await RollUp("time-in-heart-rate-zone", SetZones);
            await Daily("daily-vo2-max", p => p.DailyVo2Max?.Date, (d, p) => d with
            {
                Vo2Max = Value(p?.DailyVo2Max?.Vo2Max),
                CardioFitnessLevel = p?.DailyVo2Max?.CardioFitnessLevel
            });
            await Stream("exercise", rows => ReadExerciseAsync(accessToken, start, end, rows, ct), true);
            await Stream("hourly steps", rows => ReadHoursAsync(accessToken, "steps", start, end, zone, rows, ct), true);
        }
        if (scopes.Contains(GoogleScopes.Sleep))
            await Stream("sleep", rows => ReadSleepAsync(accessToken, start, end, rows, ct));
        if (scopes.Contains(GoogleScopes.Metrics))
        {
            await Daily("daily-resting-heart-rate", p => p.DailyRestingHeartRate?.Date,
                (d, p) => d with { RestingBpm = Value(p?.DailyRestingHeartRate?.BeatsPerMinute) });
            await Daily("daily-heart-rate-variability", p => p.DailyHeartRateVariability?.Date,
                (d, p) => d with { HrvMs = Value(p?.DailyHeartRateVariability?.AverageHeartRateVariabilityMilliseconds) });
            await Daily("daily-respiratory-rate", p => p.DailyRespiratoryRate?.Date,
                (d, p) => d with { RespiratoryRate = Value(p?.DailyRespiratoryRate?.BreathsPerMinute) });
            await Daily("daily-oxygen-saturation", p => p.DailyOxygenSaturation?.Date,
                (d, p) => d with { OxygenPercent = Value(p?.DailyOxygenSaturation?.AveragePercentage) });
            await Daily("daily-sleep-temperature-derivations", p => p.DailySleepTemperatureDerivations?.Date, (d, p) =>
            {
                var t = p?.DailySleepTemperatureDerivations;
                return d with { SkinTemperatureDelta = t?.NightlyTemperatureCelsius - t?.BaselineTemperatureCelsius };
            });
            await Daily("daily-heart-rate-zones", p => p.DailyHeartRateZones?.Date,
                (d, p) => d with { HeartZones = p?.DailyHeartRateZones?.HeartRateZones });
            await RollUp("heart-rate", (d, p) => d with
            {
                MinBpm = Value(p?.HeartRate?.BeatsPerMinuteMin),
                MaxBpm = Value(p?.HeartRate?.BeatsPerMinuteMax),
                AverageBpm = Value(p?.HeartRate?.BeatsPerMinuteAvg)
            }, 14);
            await RollUp("weight", (d, p) => d with { WeightKg = Value(p?.Weight?.WeightGramsAvg) / 1000 });
            await RollUp("body-fat", (d, p) => d with { BodyFatPercent = Value(p?.BodyFat?.BodyFatPercentageAvg) });
            await RollUp("blood-glucose", (d, p) => d with { GlucoseMgDl = Value(p?.BloodGlucose?.BloodGlucoseMilligramsPerDeciliterAvg) });
            await RollUp("core-body-temperature", (d, p) => d with { TemperatureCelsius = p?.CoreBodyTemperature?.TemperatureCelsiusAvg });
            await Stream("height", rows => ReadHeightAsync(accessToken, start, end, rows, ct), true);
            await Stream("hourly heart rate", rows => ReadHoursAsync(accessToken, "heart-rate", start, end, zone, rows, ct), true);
        }
        if (scopes.Contains(GoogleScopes.Nutrition))
        {
            await RollUp("nutrition-log", SetNutrition);
            await RollUp("hydration-log", (d, p) => d with { WaterMl = Value(p?.HydrationLog?.AmountConsumed?.MillilitersSum) });
            await Stream("meal totals", rows => ReadMealsAsync(accessToken, start, end, rows, ct), true);
        }
        if (scopes.Contains(GoogleScopes.Mindfulness))
            await Stream("mindfulness-session", rows => ReadMindfulnessAsync(accessToken, start, end, rows, ct), true);
        if (scopes.Contains(GoogleScopes.Ecg))
            await Stream("electrocardiogram", rows => ReadEventsAsync(accessToken, true, start, end, zone, rows, ct), true);
        if (scopes.Contains(GoogleScopes.Rhythm))
            await Stream("irregular-rhythm-notification", rows => ReadEventsAsync(accessToken, false, start, end, zone, rows, ct), true);
        if (scopes.Contains(GoogleScopes.Activity) && scopes.Contains(GoogleScopes.Metrics) &&
            !result.Denied.Any(error => error.Operation is "exercise" or "daily-resting-heart-rate" or "daily-heart-rate-zones"))
        {
            // Never discard the successfully synced summaries because a high-resolution read timed out.
            using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var left = 50 - System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
            if (left <= 0) budget.Cancel();
            else budget.CancelAfter(TimeSpan.FromSeconds(Math.Min(25, left)));
            try
            {
                await Stream("cardio estimate", rows => ReadCardioEstimateAsync(accessToken, start, end, zone, rows, budget.Token), true);
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                result.Denied.Add(new GoogleHealthAccessException(HttpStatusCode.RequestTimeout, Operation, "TIMEOUT"));
            }
            catch (HttpRequestException e) when (e.StatusCode != HttpStatusCode.Unauthorized)
            {
                result.Denied.Add(e as GoogleHealthAccessException ?? new GoogleHealthAccessException(
                    e.StatusCode ?? HttpStatusCode.BadGateway, Operation, e.StatusCode == HttpStatusCode.TooManyRequests
                        ? "RATE_LIMIT_EXCEEDED" : "UNAVAILABLE_STREAM"));
            }
        }
        result.Days.AddRange(days);

        Task RollUp(string type, Func<HealthDay, Rollup?, HealthDay> set, int limit = WindowDays) => Stream(type, async rows =>
        {
            var values = new Dictionary<DateOnly, Rollup>();
            foreach (var (first, until) in Windows(start, end, limit))
            {
                var range = new { start = CivilTime.Midnight(first), end = CivilTime.Midnight(until) };
                await ReadPagesAsync<Rollup>(accessToken, pageToken =>
                    new HttpRequestMessage(HttpMethod.Post, $"users/me/dataTypes/{type}/dataPoints:dailyRollUp")
                    {
                        Content = JsonContent.Create(new { range, windowSizeDays = 1, pageSize = limit, pageToken }, options: Json)
                    }, p => values[p.CivilStartTime.Date.ToDateOnly()] = p, ct);
            }
            for (var i = 0; i < rows.Length; i++)
                rows[i] = set(rows[i], values.GetValueOrDefault(rows[i].Date));
        }, type is not ("steps" or "distance" or "active-zone-minutes"));

        Task Daily(string type, Func<Point, CivilDate?> date, Func<HealthDay, Point?, HealthDay> set) => Stream(type, async rows =>
        {
            var values = new Dictionary<DateOnly, Point>();
            var url = ReconciledUrl(type, type.Replace('-', '_') + ".date", start, end);
            await ReadPagesAsync<Point>(accessToken, token => GetPage(url, token),
                p => values[(date(p) ?? throw InvalidResponse()).ToDateOnly()] = p, ct);
            for (var i = 0; i < rows.Length; i++)
                rows[i] = set(rows[i], values.GetValueOrDefault(rows[i].Date));
        }, type is not ("daily-resting-heart-rate" or "daily-heart-rate-variability"));
    }

    private async Task ReadPagesAsync<T>(string accessToken, Func<string?, HttpRequestMessage> create,
        Action<T> merge, CancellationToken ct) where T : class
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            using var request = create(token);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
            using var response = await http.SendAsync(request, ct);
            await GoogleHealthAccessException.EnsureSuccessAsync(response, Operation, ct);

            var page = await response.Content.ReadFromJsonAsync<Page<T>>(Json, ct) ?? throw InvalidResponse();
            var (points, unexpected) = request.Method == HttpMethod.Post
                ? (page.RollupDataPoints, page.DataPoints) : (page.DataPoints, page.RollupDataPoints);
            if (unexpected.Length != 0) throw InvalidResponse();
            foreach (var point in points)
                merge(point ?? throw InvalidResponse());

            token = page.NextPageToken;
            if (string.IsNullOrEmpty(token)) return;
        } while (tokens.Add(token) && tokens.Count < MaxPages);
        throw new InvalidDataException("Invalid or excessive Google Health pagination.");
    }

    private static InvalidDataException InvalidResponse() => new("Invalid Google Health response.");

    private static double? Value(double? value) =>
        value is double number && (!double.IsFinite(number) || number < 0) ? throw InvalidResponse() : value;

    [JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
    private sealed class Page<T>
    {
        public T?[] RollupDataPoints { get; init; } = [];
        public T?[] DataPoints { get; init; } = [];
        public string? NextPageToken { get; init; }
    }

    private sealed record CivilDate(int Year, int Month, int Day)
    {
        internal DateOnly ToDateOnly()
        {
            try { return new DateOnly(Year, Month, Day); }
            catch (ArgumentOutOfRangeException) { throw InvalidResponse(); }
        }
    }

    private sealed record CivilTime(CivilDate Date)
    {
        internal static CivilTime Midnight(DateOnly date) => new(new CivilDate(date.Year, date.Month, date.Day));
    }

    private sealed record Rollup(CivilTime CivilStartTime, StepSum? Steps = null,
        DistanceSum? Distance = null, ZoneSums? ActiveZoneMinutes = null, StepSum? Floors = null,
        Elevation? Altitude = null, Energy? TotalCalories = null, Energy? ActiveEnergyBurned = null,
        Active? ActiveMinutes = null, Inactive? SedentaryPeriod = null, ZoneSummary? TimeInHeartRateZone = null,
        Pulse? HeartRate = null, Weight? Weight = null, Fat? BodyFat = null, Glucose? BloodGlucose = null,
        CoreTemp? CoreBodyTemperature = null, Food? NutritionLog = null, Hydration? HydrationLog = null);
    private sealed record StepSum(long? CountSum = null);
    private sealed record DistanceSum(long? MillimetersSum = null);
    private sealed record ZoneSums(long? SumInFatBurnHeartZone = null, long? SumInCardioHeartZone = null,
        long? SumInPeakHeartZone = null)
    {
        internal double? Total()
        {
            // These are already earned (weighted) zone minutes, not time in each zone.
            var fat = Value(SumInFatBurnHeartZone);
            var cardio = Value(SumInCardioHeartZone);
            var peak = Value(SumInPeakHeartZone);
            return fat == null && cardio == null && peak == null ? null : (fat ?? 0) + (cardio ?? 0) + (peak ?? 0);
        }
    }

    private sealed record Point(Resting? DailyRestingHeartRate = null, Hrv? DailyHeartRateVariability = null,
        Breathing? DailyRespiratoryRate = null, Oxygen? DailyOxygenSaturation = null,
        SkinTemperature? DailySleepTemperatureDerivations = null, Fitness? DailyVo2Max = null,
        HeartZones? DailyHeartRateZones = null);
    private sealed record Resting(CivilDate Date, long BeatsPerMinute);
    private sealed record Hrv(CivilDate Date, double? AverageHeartRateVariabilityMilliseconds = null);
}
