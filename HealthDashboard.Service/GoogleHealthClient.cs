using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading.RateLimiting;

namespace HealthDashboard;

internal sealed class HealthRead
{
    internal List<HealthDay> Days { get; } = [];
    internal List<GoogleHealthAccessException> Denied { get; } = [];
    internal HashSet<string> Requested { get; } = new(StringComparer.Ordinal);
    internal HashSet<string> Succeeded { get; } = new(StringComparer.Ordinal);
    internal int Completed => Succeeded.Count;
}

internal sealed partial class GoogleHealthClient(HttpClient http, Action? retrying = null, RateLimiter? quota = null,
    bool isolateFailures = false)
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
        DateOnly from, DateOnly through, CancellationToken ct, IReadOnlyList<HealthDay>? cached = null, TimeZoneInfo? zone = null,
        CancellationToken deadline = default, IReadOnlySet<string>? selected = null)
    {
        ct.ThrowIfCancellationRequested();
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct, deadline);
        ArgumentOutOfRangeException.ThrowIfLessThan(through, from);
        var end = through.AddDays(1);
        var result = new HealthRead();
        var previous = cached?.ToDictionary(d => d.Date);
        while (from < end)
        {
            var until = selected is { Count: 1 } && selected.Contains("electrocardiogram")
                ? end : DateOnly.FromDayNumber(Math.Min(from.DayNumber + WindowDays, end.DayNumber));
            await ReadWindowAsync(accessToken, scopes, from, until, result, previous, zone ?? TimeZoneInfo.Utc, budget.Token, selected);
            ct.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested) break;
            from = until;
        }
        return result;
    }

    private sealed record StreamRead(string Type, bool Supplemental,
        Func<GoogleHealthClient, CancellationToken, Task<Func<HealthDay, HealthDay>>> Fetch);

    private async Task ReadWindowAsync(string accessToken, IReadOnlySet<string> scopes, DateOnly start, DateOnly end,
        HealthRead result, IReadOnlyDictionary<DateOnly, HealthDay>? previous, TimeZoneInfo zone, CancellationToken ct,
        IReadOnlySet<string>? selected)
    {
        var days = Enumerable.Range(0, end.DayNumber - start.DayNumber)
            .Select(i => start.AddDays(i)).Select(date => previous?.GetValueOrDefault(date) ?? new HealthDay(date)).ToArray();

        var streams = new List<StreamRead>();
        void Stream(string type, Func<GoogleHealthClient, CancellationToken, Task<Func<HealthDay, HealthDay>>> fetch,
            bool supplemental = false)
        {
            if (selected == null || selected.Contains(type)) streams.Add(new(type, supplemental, fetch));
        }

        async ValueTask ReadStream(StreamRead stream, CancellationToken token)
        {
            var reader = new GoogleHealthClient(http, retrying, quota) { Operation = stream.Type };
            try
            {
                var apply = await stream.Fetch(reader, token);
                // No network waits under the lock. Apply a complete stream to the latest rows, not a stale snapshot.
                lock (result)
                {
                    days = days.Select(apply).ToArray();
                    result.Succeeded.Add(stream.Type);
                }
            }
            catch (GoogleHealthAccessException e) when (!e.Global || stream.Supplemental && e.Reason == "API_PRIVATE_PREVIEW_ACCESS_DENIED")
            {
                lock (result) result.Denied.Add(e);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested)
            {
                Issue(null, "TIMEOUT");
            }
            catch (HttpRequestException e) when (GoogleRequests.Transient(e.StatusCode))
            {
                Issue(e.StatusCode, e.StatusCode is null ? "NETWORK_ERROR" :
                    e.StatusCode is HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout ? "TIMEOUT" : "HTTP_ERROR");
            }
            catch (IOException) when (!token.IsCancellationRequested)
            {
                Issue(null, "NETWORK_ERROR");
            }
            catch (HttpRequestException e) when ((isolateFailures || stream.Supplemental) && e is not GoogleHealthAccessException &&
                e.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.NotFound)
            {
                Issue(e.StatusCode, "UNAVAILABLE_STREAM");
            }
            catch (Exception e) when ((isolateFailures || stream.Supplemental) && e is JsonException or InvalidDataException)
            {
                Issue(HttpStatusCode.OK, "INVALID_RESPONSE");
            }
            catch (Exception e) when (isolateFailures && !token.IsCancellationRequested &&
                e is not (HttpRequestException or OperationCanceledException or OutOfMemoryException))
            {
                // A bad metric must not discard its successful siblings or abort every subsequent resume.
                lock (result) result.Denied.Add(new GoogleHealthAccessException(null, stream.Type, "READ_FAILED", e.GetType().Name));
            }
            catch (Exception) when (!token.IsCancellationRequested)
            {
                Operation = stream.Type;
                throw;
            }

            void Issue(HttpStatusCode? status, string reason)
            {
                lock (result) result.Denied.Add(new GoogleHealthAccessException(status, stream.Type, reason));
            }
        }

        if (scopes.Contains(GoogleScopes.Sleep))
            Stream("sleep", (reader, token) => reader.ReadSleepAsync(accessToken, start, end, token));
        if (scopes.Contains(GoogleScopes.Activity))
        {
            Stream("exercise", (reader, token) => reader.ReadExerciseAsync(accessToken, start, end, token), true);
            RollUp("steps", (day, p) => day with { Steps = Value(p?.Steps?.CountSum) });
            RollUp("distance", (day, p) => day with { DistanceMeters = Value(p?.Distance?.MillimetersSum) / 1000 });
            RollUp("active-zone-minutes", (day, p) => day with { ActiveZoneMinutes = p?.ActiveZoneMinutes?.Total() });
            RollUp("total-calories", (d, p) => d with { TotalCalories = Value(p?.TotalCalories?.KcalSum) }, 14);
            RollUp("active-minutes", SetActiveMinutes, 14);
            RollUp("floors", (d, p) => d with { Floors = Value(p?.Floors?.CountSum) });
            RollUp("altitude", (d, p) => d with { ElevationMeters = Finite(p?.Altitude?.GainMillimetersSum) / 1000 });
            RollUp("active-energy-burned", (d, p) => d with { ActiveCalories = Value(p?.ActiveEnergyBurned?.KcalSum) });
            RollUp("sedentary-period", (d, p) => d with { SedentaryMinutes = DurationMinutes(p?.SedentaryPeriod?.DurationSum) });
            RollUp("time-in-heart-rate-zone", SetZones);
            Daily("daily-vo2-max", p => p.DailyVo2Max?.Date, (d, p) => d with
            {
                Vo2Max = Value(p?.DailyVo2Max?.Vo2Max),
                CardioFitnessLevel = p?.DailyVo2Max?.CardioFitnessLevel
            });
            Stream("hourly steps", (reader, token) => reader.ReadHoursAsync(accessToken, "steps", start, end, zone, token), true);
        }
        if (scopes.Contains(GoogleScopes.Metrics))
        {
            Daily("daily-resting-heart-rate", p => p.DailyRestingHeartRate?.Date,
                (d, p) => d with { RestingBpm = Value(p?.DailyRestingHeartRate?.BeatsPerMinute) });
            Daily("daily-heart-rate-variability", p => p.DailyHeartRateVariability?.Date,
                (d, p) => d with { HrvMs = Value(p?.DailyHeartRateVariability?.AverageHeartRateVariabilityMilliseconds) });
            Daily("daily-respiratory-rate", p => p.DailyRespiratoryRate?.Date,
                (d, p) => d with { RespiratoryRate = Value(p?.DailyRespiratoryRate?.BreathsPerMinute) });
            Daily("daily-oxygen-saturation", p => p.DailyOxygenSaturation?.Date,
                (d, p) => d with { OxygenPercent = Value(p?.DailyOxygenSaturation?.AveragePercentage) });
            Daily("daily-sleep-temperature-derivations", p => p.DailySleepTemperatureDerivations?.Date, (d, p) =>
            {
                var t = p?.DailySleepTemperatureDerivations;
                return d with
                {
                    SkinTemperatureDelta = Finite(Finite(t?.NightlyTemperatureCelsius) - Finite(t?.BaselineTemperatureCelsius))
                };
            });
            Daily("daily-heart-rate-zones", p => p.DailyHeartRateZones?.Date,
                (d, p) => d with { HeartZones = p?.DailyHeartRateZones?.HeartRateZones });
            RollUp("heart-rate", (d, p) => d with
            {
                MinBpm = Value(p?.HeartRate?.BeatsPerMinuteMin),
                MaxBpm = Value(p?.HeartRate?.BeatsPerMinuteMax),
                AverageBpm = Value(p?.HeartRate?.BeatsPerMinuteAvg)
            }, 14);
            Stream("hourly heart rate", (reader, token) => reader.ReadHoursAsync(accessToken, "heart-rate", start, end, zone, token), true);
            RollUp("weight", (d, p) => d with { WeightKg = Value(p?.Weight?.WeightGramsAvg) / 1000 });
            RollUp("body-fat", (d, p) => d with { BodyFatPercent = Value(p?.BodyFat?.BodyFatPercentageAvg) });
            RollUp("blood-glucose", (d, p) => d with { GlucoseMgDl = Value(p?.BloodGlucose?.BloodGlucoseMilligramsPerDeciliterAvg) });
            RollUp("core-body-temperature", (d, p) => d with { TemperatureCelsius = Finite(p?.CoreBodyTemperature?.TemperatureCelsiusAvg) });
            Stream("height", (reader, token) => reader.ReadHeightAsync(accessToken, start, end, token), true);
        }
        if (scopes.Contains(GoogleScopes.Nutrition))
        {
            RollUp("nutrition-log", SetNutrition);
            RollUp("hydration-log", (d, p) => d with { WaterMl = Value(p?.HydrationLog?.AmountConsumed?.MillilitersSum) });
            Stream("meal totals", (reader, token) => reader.ReadMealsAsync(accessToken, start, end, token), true);
        }
        if (scopes.Contains(GoogleScopes.Mindfulness))
            Stream("mindfulness-session", (reader, token) => reader.ReadMindfulnessAsync(accessToken, start, end, token), true);
        if (scopes.Contains(GoogleScopes.Ecg))
            Stream("electrocardiogram", (reader, token) => reader.ReadEventsAsync(accessToken, true, start, end, zone, token), true);
        if (scopes.Contains(GoogleScopes.Rhythm))
            Stream("irregular-rhythm-notification", (reader, token) => reader.ReadEventsAsync(accessToken, false, start, end, zone, token), true);

        var cardio = (selected == null || selected.Contains("cardio estimate")) &&
            scopes.Contains(GoogleScopes.Activity) && scopes.Contains(GoogleScopes.Metrics);
        result.Requested.UnionWith(streams.Select(s => s.Type));
        if (cardio) result.Requested.Add("cardio estimate");
        try
        {
            await Parallel.ForEachAsync(streams, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, ReadStream);
            if (cardio && !result.Denied.Any(error => error.Operation is "exercise" or "daily-resting-heart-rate" or "daily-heart-rate-zones"))
            {
                // Cardio depends on complete exercise, resting rate and personal zones.
                Operation = "cardio estimate";
                var staged = days.ToArray();
                try
                {
                    await ReadCardioEstimateAsync(accessToken, start, end, zone, staged, ct,
                        previous?.GetValueOrDefault(start.AddDays(-1))?.Workouts);
                    days = staged;
                    result.Succeeded.Add(Operation);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    result.Denied.Add(new GoogleHealthAccessException(null, Operation, "TIMEOUT"));
                }
                catch (IOException) when (!ct.IsCancellationRequested)
                {
                    result.Denied.Add(new GoogleHealthAccessException(null, Operation, "NETWORK_ERROR"));
                }
                catch (HttpRequestException e) when (e.StatusCode != HttpStatusCode.Unauthorized)
                {
                    result.Denied.Add(e as GoogleHealthAccessException ?? new GoogleHealthAccessException(
                        e.StatusCode, Operation, e.StatusCode == HttpStatusCode.TooManyRequests
                            ? "RATE_LIMIT_EXCEEDED" : "UNAVAILABLE_STREAM"));
                }
                catch (Exception e) when (e is JsonException or InvalidDataException)
                {
                    result.Denied.Add(new GoogleHealthAccessException(null, Operation, "INVALID_RESPONSE"));
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            result.Denied.Add(new GoogleHealthAccessException(null, "sync", "SYNC_DEADLINE"));
        }
        catch (HttpRequestException e) when (result.Completed > 0 &&
            (e.StatusCode == HttpStatusCode.TooManyRequests || e is GoogleHealthAccessException { Reason: "RATE_LIMIT_EXCEEDED" }))
        {
            result.Denied.Add(e as GoogleHealthAccessException ?? new GoogleHealthAccessException(e.StatusCode, Operation, "RATE_LIMIT_EXCEEDED"));
        }
        result.Days.AddRange(days);

        void RollUp(string type, Func<HealthDay, Rollup?, HealthDay> set, int limit = WindowDays) => Stream(type, async (reader, token) =>
        {
            var values = new Dictionary<DateOnly, Rollup>();
            foreach (var (first, until) in Windows(start, end, limit))
            {
                var range = new { start = CivilTime.Midnight(first), end = CivilTime.Midnight(until) };
                await reader.ReadPagesAsync<Rollup>(accessToken, pageToken =>
                    new HttpRequestMessage(HttpMethod.Post, $"users/me/dataTypes/{type}/dataPoints:dailyRollUp")
                    {
                        Content = JsonContent.Create(new { range, windowSizeDays = 1, pageSize = limit, pageToken }, options: Json)
                    }, p => values[p.CivilStartTime.Date.ToDateOnly()] = p, token);
            }
            return day => set(day, values.GetValueOrDefault(day.Date));
        }, type is not ("steps" or "distance" or "active-zone-minutes"));

        void Daily(string type, Func<Point, CivilDate?> date, Func<HealthDay, Point?, HealthDay> set) => Stream(type, async (reader, token) =>
        {
            var values = new Dictionary<DateOnly, Point>();
            var url = ReconciledUrl(type, type.Replace('-', '_') + ".date", start, end);
            await reader.ReadPagesAsync<Point>(accessToken, page => GetPage(url, page),
                p => values[(date(p) ?? throw InvalidResponse()).ToDateOnly()] = p, token);
            return day => set(day, values.GetValueOrDefault(day.Date));
        }, type is not ("daily-resting-heart-rate" or "daily-heart-rate-variability"));
    }

    private async Task ReadPagesAsync<T>(string accessToken, Func<string?, HttpRequestMessage> create,
        Action<T> merge, CancellationToken ct) where T : class
    {
        var tokens = new HashSet<string>(StringComparer.Ordinal);
        string? token = null;
        do
        {
            var pageToken = token;
            var rollup = false;
            using var response = await GoogleRequests.SendAsync(http, () =>
            {
                var request = create(pageToken);
                rollup = request.Method == HttpMethod.Post;
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
                return request;
            }, ct, retrying, quota);
            await GoogleHealthAccessException.EnsureSuccessAsync(response, Operation, ct);

            var page = await response.Content.ReadFromJsonAsync<Page<T>>(Json, ct) ?? throw InvalidResponse();
            var (points, unexpected) = rollup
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

    // Google can encode non-finite doubles as strings. Reject them while the metric is
    // still isolated, before the strict JSON writer commits a whole batch of days.
    private static double? Finite(double? value) =>
        value is double number && !double.IsFinite(number) ? throw InvalidResponse() : value;

    private static double? Value(double? value) => value < 0 ? throw InvalidResponse() : Finite(value);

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
