using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GoogleHealthDashboard;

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

    internal async Task<IReadOnlyList<HealthDay>> ReadAsync(string accessToken, IReadOnlySet<string> scopes,
        DateOnly from, DateOnly through, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(through, from);
        var end = through.AddDays(1);
        var days = new List<HealthDay>();
        while (from < end)
        {
            var until = DateOnly.FromDayNumber(Math.Min(from.DayNumber + WindowDays, end.DayNumber));
            days.AddRange(await ReadWindowAsync(accessToken, scopes, from, until, ct));
            from = until;
        }
        return days;
    }

    private async Task<HealthDay[]> ReadWindowAsync(string accessToken, IReadOnlySet<string> scopes,
        DateOnly start, DateOnly end, CancellationToken ct)
    {
        var days = Enumerable.Range(0, end.DayNumber - start.DayNumber)
            .Select(i => new HealthDay(start.AddDays(i))).ToArray();

        void Update(DateOnly date, Func<HealthDay, HealthDay> merge)
        {
            if (date < start || date >= end) return;
            var index = date.DayNumber - start.DayNumber;
            days[index] = merge(days[index]);
        }

        if (scopes.Contains(GoogleScopes.Activity))
        {
            await RollUp("steps", (day, p) => day with { Steps = Value(p.Steps?.CountSum) });
            await RollUp("distance", (day, p) => day with { DistanceMeters = Value(p.Distance?.MillimetersSum) / 1000 });
            await RollUp("active-zone-minutes", (day, p) => day with { ActiveZoneMinutes = p.ActiveZoneMinutes?.Total() });
        }
        if (scopes.Contains(GoogleScopes.Sleep))
        {
            var sessions = new HashSet<string>(StringComparer.Ordinal);
            await Reconcile("sleep", p =>
            {
                var sleep = p.Sleep ?? throw InvalidResponse();
                if (sleep.Summary?.MinutesAsleep is not { } minutes) return;
                if (p.DataPointName is { Length: > 0 } name && !sessions.Add(name)) return;
                Update(sleep.Interval.WakeDate(), day => day with { SleepMinutes = (day.SleepMinutes ?? 0) + Value(minutes) });
            });
        }
        if (scopes.Contains(GoogleScopes.Metrics))
        {
            await Reconcile("daily-resting-heart-rate", p =>
            {
                var rate = p.DailyRestingHeartRate ?? throw InvalidResponse();
                Update(rate.Date.ToDateOnly(), day => day with { RestingBpm = Value(rate.BeatsPerMinute) });
            });
            await Reconcile("daily-heart-rate-variability", p =>
            {
                var hrv = p.DailyHeartRateVariability ?? throw InvalidResponse();
                Update(hrv.Date.ToDateOnly(), day => day with { HrvMs = Value(hrv.AverageHeartRateVariabilityMilliseconds) });
            });
        }
        return days;

        Task RollUp(string type, Func<HealthDay, Rollup, HealthDay> merge)
        {
            // CivilDateTime without a time is local midnight, including on DST change days.
            var range = new { start = CivilTime.Midnight(start), end = CivilTime.Midnight(end) };
            return ReadPagesAsync<Rollup>(accessToken, pageToken =>
                new HttpRequestMessage(HttpMethod.Post, $"users/me/dataTypes/{type}/dataPoints:dailyRollUp")
                {
                    Content = JsonContent.Create(new { range, windowSizeDays = 1, pageSize = WindowDays, pageToken }, options: Json)
                }, p => Update(p.CivilStartTime.Date.ToDateOnly(), day => merge(day, p)), ct);
        }

        Task Reconcile(string type, Action<Point> merge)
        {
            var sleep = type == "sleep";
            var field = sleep ? "sleep.interval.civil_end_time" : type.Replace('-', '_') + ".date";
            var filter = FormattableString.Invariant($"{field} >= \"{start:yyyy-MM-dd}\" AND {field} < \"{end:yyyy-MM-dd}\"");
            var url = $"users/me/dataTypes/{type}/dataPoints:reconcile?filter={Uri.EscapeDataString(filter)}&pageSize={(sleep ? 25 : WindowDays)}";
            if (sleep)
                url += "&fields=nextPageToken,dataPoints(dataPointName,sleep(interval(civilEndTime,endTime,endUtcOffset),summary(minutesAsleep)))";
            return ReadPagesAsync<Point>(accessToken, token => new HttpRequestMessage(HttpMethod.Get,
                token == null ? url : url + "&pageToken=" + Uri.EscapeDataString(token)), merge, ct);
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
            if (!response.IsSuccessStatusCode)
                throw new HttpRequestException("Google Health request failed.", null, response.StatusCode);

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
