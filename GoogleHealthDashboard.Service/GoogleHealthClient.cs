using System.Globalization;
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

internal sealed class GoogleHealthClient(HttpClient http)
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
        DateOnly from, DateOnly through, CancellationToken ct, IReadOnlyList<HealthDay>? cached = null)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(through, from);
        var end = through.AddDays(1);
        var result = new HealthRead();
        var previous = cached?.ToDictionary(d => d.Date);
        while (from < end)
        {
            var until = DateOnly.FromDayNumber(Math.Min(from.DayNumber + WindowDays, end.DayNumber));
            await ReadWindowAsync(accessToken, scopes, from, until, result, previous, ct);
            from = until;
        }
        return result;
    }

    private async Task ReadWindowAsync(string accessToken, IReadOnlySet<string> scopes, DateOnly start, DateOnly end,
        HealthRead result, IReadOnlyDictionary<DateOnly, HealthDay>? previous, CancellationToken ct)
    {
        var days = Enumerable.Range(0, end.DayNumber - start.DayNumber)
            .Select(i => start.AddDays(i)).Select(date => previous?.GetValueOrDefault(date) ?? new HealthDay(date)).ToArray();

        // Commit a metric only after its last page. A denied page keeps the previous
        // readings, while a successful response with no readings clears stale values.
        async Task ReadMetric<T>(string type, Func<string?, HttpRequestMessage> request,
            Func<T, (DateOnly Date, double? Value)?> project, Func<HealthDay, double?, HealthDay> set) where T : class
        {
            Operation = type;
            var values = new double?[days.Length];
            try
            {
                await ReadPagesAsync<T>(accessToken, request, point =>
                {
                    if (project(point) is not { } sample || sample.Date < start || sample.Date >= end) return;
                    var i = sample.Date.DayNumber - start.DayNumber;
                    values[i] = type == "sleep" ? (values[i] ?? 0) + sample.Value : sample.Value;
                }, ct);
                for (var i = 0; i < days.Length; i++)
                    days[i] = set(days[i], values[i]);
                result.Completed++;
            }
            catch (GoogleHealthAccessException e) when (!e.Global)
            {
                result.Denied.Add(e);
            }
        }

        if (scopes.Contains(GoogleScopes.Activity))
        {
            await RollUp("steps", p => Value(p.Steps?.CountSum), (day, n) => day with { Steps = n });
            await RollUp("distance", p => Value(p.Distance?.MillimetersSum) / 1000, (day, n) => day with { DistanceMeters = n });
            await RollUp("active-zone-minutes", p => p.ActiveZoneMinutes?.Total(), (day, n) => day with { ActiveZoneMinutes = n });
        }
        if (scopes.Contains(GoogleScopes.Sleep))
        {
            var sessions = new HashSet<string>(StringComparer.Ordinal);
            await Reconcile("sleep", p =>
            {
                var sleep = p.Sleep ?? throw InvalidResponse();
                if (sleep.Summary?.MinutesAsleep is not { } minutes) return null;
                if (p.DataPointName is { Length: > 0 } name && !sessions.Add(name)) return null;
                return (sleep.Interval.WakeDate(), Value(minutes));
            }, (day, n) => day with { SleepMinutes = n });
        }
        if (scopes.Contains(GoogleScopes.Metrics))
        {
            await Reconcile("daily-resting-heart-rate", p =>
            {
                var rate = p.DailyRestingHeartRate ?? throw InvalidResponse();
                return (rate.Date.ToDateOnly(), Value(rate.BeatsPerMinute));
            }, (day, n) => day with { RestingBpm = n });
            await Reconcile("daily-heart-rate-variability", p =>
            {
                var hrv = p.DailyHeartRateVariability ?? throw InvalidResponse();
                return (hrv.Date.ToDateOnly(), Value(hrv.AverageHeartRateVariabilityMilliseconds));
            }, (day, n) => day with { HrvMs = n });
        }
        result.Days.AddRange(days);

        Task RollUp(string type, Func<Rollup, double?> value, Func<HealthDay, double?, HealthDay> set)
        {
            // CivilDateTime without a time is local midnight, including on DST change days.
            var range = new { start = CivilTime.Midnight(start), end = CivilTime.Midnight(end) };
            return ReadMetric<Rollup>(type, pageToken =>
                new HttpRequestMessage(HttpMethod.Post, $"users/me/dataTypes/{type}/dataPoints:dailyRollUp")
                {
                    Content = JsonContent.Create(new { range, windowSizeDays = 1, pageSize = WindowDays, pageToken }, options: Json)
                }, p => (p.CivilStartTime.Date.ToDateOnly(), value(p)), set);
        }

        Task Reconcile(string type, Func<Point, (DateOnly, double?)?> project, Func<HealthDay, double?, HealthDay> set)
        {
            var sleep = type == "sleep";
            var field = sleep ? "sleep.interval.civil_end_time" : type.Replace('-', '_') + ".date";
            var filter = FormattableString.Invariant($"{field} >= \"{start:yyyy-MM-dd}\" AND {field} < \"{end:yyyy-MM-dd}\"");
            var url = $"users/me/dataTypes/{type}/dataPoints:reconcile?filter={Uri.EscapeDataString(filter)}&pageSize={(sleep ? 25 : WindowDays)}";
            if (sleep)
                url += "&fields=nextPageToken,dataPoints(dataPointName,sleep(interval(civilEndTime,endTime,endUtcOffset),summary(minutesAsleep)))";
            return ReadMetric<Point>(type, token => new HttpRequestMessage(HttpMethod.Get,
                token == null ? url : url + "&pageToken=" + Uri.EscapeDataString(token)), project, set);
        }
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
        DistanceSum? Distance = null, ZoneSums? ActiveZoneMinutes = null);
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

    private sealed record Point(string? DataPointName = null, SleepSession? Sleep = null,
        Resting? DailyRestingHeartRate = null, Hrv? DailyHeartRateVariability = null);
    private sealed record Resting(CivilDate Date, long BeatsPerMinute);
    private sealed record Hrv(CivilDate Date, double? AverageHeartRateVariabilityMilliseconds = null);
    private sealed record SleepSession(SleepInterval Interval, SleepSummary? Summary = null);
    private sealed record SleepSummary(long? MinutesAsleep = null);
    private sealed record SleepInterval(CivilTime? CivilEndTime = null, DateTimeOffset? EndTime = null,
        string? EndUtcOffset = null)
    {
        internal DateOnly WakeDate()
        {
            if (CivilEndTime != null) return CivilEndTime.Date.ToDateOnly();
            if (EndTime == null || EndUtcOffset == null || !EndUtcOffset.EndsWith('s') ||
                !int.TryParse(EndUtcOffset.AsSpan(..^1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var seconds)
                || Math.Abs((long)seconds) > 18 * 3600)
                throw InvalidResponse();
            try { return DateOnly.FromDateTime(EndTime.Value.UtcDateTime.AddSeconds(seconds)); }
            catch (ArgumentOutOfRangeException) { throw InvalidResponse(); }
        }
    }
}
