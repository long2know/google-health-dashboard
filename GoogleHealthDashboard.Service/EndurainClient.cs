using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace GoogleHealthDashboard;

internal sealed record EndurainZone(int Number, string? Range, int Seconds);

internal sealed record EndurainActivity(
    WorkoutLinks Links, WorkoutSample[] Samples, string? Name, string? Location, double? AverageBpm, double? MaxBpm,
    double? ElevationGainMeters, double? ElevationLossMeters, double? AverageSpeedMps, double? MaxSpeedMps,
    double? AverageCadence, double? MaxCadence, double? AveragePowerWatts, double? MaxPowerWatts, EndurainZone[] Zones);

internal sealed class EndurainClient(HttpClient http)
{
    private const int MaxPages = 4, PageSize = 50, MaxPoints = 2400, MaxBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    internal Task VerifyAsync(EndurainConnection connection, CancellationToken ct) =>
        ReadPageAsync(connection, 1, 1, "", ct);

    internal async Task<EndurainActivity?> FindAsync(EndurainConnection connection, WorkoutSummary workout,
        DateOnly date, WorkoutLinks? links, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (links is not null && !links.IsValid()) return null;
        var prefix = connection.BaseUrl + "/activity/";
        Guid? linkedId = links?.Endurain is { } url && url.StartsWith(prefix, StringComparison.Ordinal) &&
            Guid.TryParseExact(url[prefix.Length..], "D", out var id) ? id : null;
        var strava = links?.Strava;
        if (linkedId == null && strava == null && (links?.Endurain != null || workout.StartTime == null)) return null;

        // Endurain filters by each activity's local date. Allow for different zones, but compare absolute instants.
        var range = FormattableString.Invariant($"&start_date={date.AddDays(-1):yyyy-MM-dd}&end_date={date.AddDays(1):yyyy-MM-dd}");
        var rows = new Dictionary<Guid, Summary>();
        int? total = null;
        for (var number = 1; ; number++)
        {
            var page = await ReadPageAsync(connection, PageSize, number, range, ct);
            total ??= page.Total;
            if (total > PageSize * MaxPages || page.Total != total) return null;
            foreach (var row in page.Items)
                if (row == null || row.Id == Guid.Empty || !rows.TryAdd(row.Id, row)) return null;
            if (page.Next == null) break;
            if (number >= MaxPages || page.Next != number + 1 || page.Items.Length == 0) return null;
        }
        if (total != null && total != rows.Count) return null;

        var candidates = rows.Values.AsEnumerable();
        if (linkedId != null) candidates = candidates.Where(row => row.Id == linkedId);
        else if (strava != null && candidates.Any(row => row.StravaUrl == strava))
            candidates = candidates.Where(row => row.StravaUrl == strava);
        else candidates = candidates.Where(row => (strava == null || row.StravaUrl == null) && row.Matches(workout));
        if (candidates.Take(2).ToArray() is not [var match]) return null;

        // Only a selected owner row may trigger a detail read. v0.22.5 lists normally project the Strava ID directly.
        var original = match.StravaUrl;
        if (original == null && match.Sources == null)
        {
            var detail = await OptionalAsync<Summary>(connection, $"/{match.Id:D}", ct);
            if (detail?.Id == match.Id) original = detail.StravaUrl;
        }
        if (strava != null && original != strava) return null;

        var streams = await OptionalAsync<Streams>(connection, $"/{match.Id:D}/streams?max_points={MaxPoints}", ct);
        var place = Text(match.City) ?? Text(match.Town);
        var country = Text(match.Country);
        var location = place != null && country != null ? $"{place}, {country}" : place ?? country;
        return new(new(original, prefix + match.Id.ToString("D")), streams?.Samples() ?? [],
            Text(match.Name), location, Valid(match.AverageHr, 1, 254), Valid(match.MaxHr, 1, 254),
            Valid(match.ElevationGain, 0, 1_000_000), Valid(match.ElevationLoss, 0, 1_000_000),
            Valid(match.AverageSpeed, 0, 150), Valid(match.MaxSpeed, 0, 150),
            Valid(match.AverageCad, 0, 500), Valid(match.MaxCad, 0, 500),
            Valid(match.AveragePower, 0, 10_000), Valid(match.MaxPower, 0, 10_000), streams?.Zones() ?? []);

        string? Text(string? value) => value?.Trim() is { Length: > 0 and <= 250 } text &&
            !text.Any(char.IsControl) && !text.Contains(connection.ApiKey, StringComparison.Ordinal) ? text : null;
    }

    private async Task<T?> OptionalAsync<T>(EndurainConnection connection, string suffix, CancellationToken ct) where T : class
    {
        try { return await ReadAsync<T>(connection, suffix, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<ActivityPage> ReadPageAsync(EndurainConnection connection, int size, int number, string range,
        CancellationToken ct)
    {
        var page = await ReadAsync<ActivityPage>(connection, $"?num_records={size}&page_number={number}{range}", ct);
        if (page == null || page.Items.Length > size || page.Page != null && page.Page != number || page.Total < 0)
            throw new InvalidDataException("Invalid Endurain activity page.");
        return page;
    }

    private async Task<T?> ReadAsync<T>(EndurainConnection connection, string suffix, CancellationToken ct) where T : class
    {
        if (!connection.BaseUrl.StartsWith("https://", StringComparison.Ordinal) ||
            !WorkoutLinks.IsEndurainAddress(connection.BaseUrl) || string.IsNullOrWhiteSpace(connection.ApiKey) ||
            connection.ApiKey.Any(char.IsControl)) throw new InvalidDataException("Invalid Endurain connection.");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{connection.BaseUrl}/api/v1/activities{suffix}");
        request.Headers.Add("X-API-Key", connection.ApiKey);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException("Endurain request failed.", null, response.StatusCode);
        await response.Content.LoadIntoBufferAsync(MaxBytes, ct);
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        try { return await JsonSerializer.DeserializeAsync<T>(stream, Json, ct); }
        catch (JsonException) { return null; }
    }

    private static double? Valid(double? value, double min, double max) => value >= min && value <= max ? value : null;

    private sealed record ActivityPage(Summary?[] Items, int? Page = null, int? Total = null, int? Next = null);
    private sealed record Source(string? Kind = null, string? ExternalId = null);

    private sealed record Summary(Guid Id, string? ActivityType = null, DateTime? StartTime = null,
        double? TotalElapsedTime = null, double? TotalTimerTime = null, double? Distance = null,
        [property: JsonNumberHandling(JsonNumberHandling.AllowReadingFromString)] long? StravaActivityId = null,
        string? Name = null, string? City = null, string? Town = null, string? Country = null,
        double? AverageHr = null, double? MaxHr = null, double? ElevationGain = null, double? ElevationLoss = null,
        double? AverageSpeed = null, double? MaxSpeed = null, double? AverageCad = null, double? MaxCad = null,
        double? AveragePower = null, double? MaxPower = null, Source?[]? Sources = null)
    {
        internal string? StravaUrl
        {
            get
            {
                const string root = "https://www.strava.com/activities/";
                if (StravaActivityId is > 0) return root + StravaActivityId.Value.ToString(CultureInfo.InvariantCulture);
                var ids = Sources?.Where(source => source?.Kind == "strava").Select(source => source!.ExternalId)
                    .Where(id => WorkoutSummary.IsId(id) && id![0] != '0').Distinct().Take(2).ToArray();
                return ids is [var id] ? root + id : null;
            }
        }

        internal bool Matches(WorkoutSummary workout)
        {
            if (workout.StartTime is not { } expected || StartTime is not { Kind: not DateTimeKind.Unspecified } start ||
                Math.Abs((start.ToUniversalTime() - expected.UtcDateTime).TotalSeconds) > 90 || !Compatible(workout))
                return false;

            var duration = workout.ElapsedSeconds is > 0 && TotalElapsedTime is > 0
                ? Close(workout.ElapsedSeconds, TotalElapsedTime, 20)
                : Close(workout.DurationSeconds, TotalTimerTime ?? TotalElapsedTime, 20);
            var distance = Close(workout.DistanceMeters, Distance, 50);
            return (duration == true || distance == true) && duration != false && distance != false;

            static bool? Close(double? expected, double? actual, double tolerance) =>
                expected is > 0 && actual is > 0
                    ? Math.Abs(expected.Value - actual.Value) <= Math.Max(tolerance, expected.Value * .05) : null;
        }

        private bool Compatible(WorkoutSummary workout) => ActivityType switch
        {
            "run" or "trail_run" or "virtual_run" or "track_run" or "treadmill_run" => workout.IsRun,
            "ride" or "gravel_ride" or "mtb_ride" or "virtual_ride" or "commuting_ride" or "indoor_ride" or
                "mixed_surface_ride" or "ebike_ride" or "ebike_mountain_ride" => workout.Type is "BIKING" or
                "OUTDOOR_BIKE" or "MOUNTAIN_BIKE" or "GRAVEL_BIKING" or "ELECTRIC_BIKE" or "STATIONARY_BIKE"
                or "TRACK_CYCLING" or "CYCLOCROSS" or "BIKEPACKING" or "SPINNING" or "SOULCYCLE",
            "walk" or "indoor_walk" => workout.Type is "WALKING" or "TREADMILL_WALK" or "STROLLER_WALK"
                or "INCLINE_WALK" or "DOG_WALKING" or "POWER_WALKING" or "RACE_WALKING" or "NORDIC_WALKING" or "WALK_WITH_WEIGHTS",
            "hike" => workout.Type == "HIKING",
            "lap_swimming" => workout.Type is "SWIMMING" or "SWIMMING_POOL",
            "open_water_swimming" => workout.Type is "SWIMMING" or "SWIMMING_OPEN_WATER",
            "strength_training" => workout.Type is "STRENGTH_TRAINING" or "FUNCTIONAL_STRENGTH_TRAINING" or "WEIGHTS"
                or "WEIGHTLIFTING" or "WEIGHT_MACHINES" or "FREE_WEIGHTS" or "POWERLIFTING" or "OLYMPIC_WEIGHTLIFTING",
            "rowing" => workout.Type is "ROWING" or "ROWING_MACHINE",
            "alpine_ski" => workout.Type is "SKIING" or "DOWNHILL_SKI",
            "nordic_ski" => workout.Type == "CROSS_COUNTRY_SKI",
            "snowboard" => workout.Type == "SNOWBOARDING",
            "snow_shoeing" => workout.Type == "SNOWSHOEING",
            "jump_rope" => workout.Type == "JUMPING_ROPE",
            "pickleball" => workout.Type == "PICKELBALL",
            "yoga" or "tennis" or "table_tennis" or "hiit" or "crossfit" or "soccer" or "kayaking" or "sailing"
                or "padel" or "squash" or "racquetball" or "badminton" or "multisport"
                => ActivityType.Equals(workout.Type, StringComparison.OrdinalIgnoreCase),
            _ => false
        };
    }

    private sealed record Zone(string? Hr = null, int? TimeSeconds = null);
    private sealed record Streams(int?[]? OffsetsMs = null, double?[]? Distance = null, double?[]? Elevation = null,
        double?[]? HeartRate = null, double?[]? Speed = null, double?[]? Cadence = null, double?[]? Power = null,
        double?[]? Temperature = null, double?[]? Latitude = null, double?[]? Longitude = null,
        Dictionary<string, Zone?>? HeartRateZones = null)
    {
        internal EndurainZone[] Zones()
        {
            var zones = new List<EndurainZone>();
            for (var i = 1; i <= 5; i++)
            {
                var zone = HeartRateZones?.GetValueOrDefault($"zone_{i}");
                if (zone?.TimeSeconds is not (>= 0 and <= 1_209_600)) continue;
                var range = zone.Hr is { Length: > 0 and <= 20 } hr &&
                    hr.All(c => char.IsAsciiDigit(c) || c is ' ' or '-' or '<' or '>' or '+') ? hr : null;
                zones.Add(new(i, range, zone.TimeSeconds.Value));
            }
            return zones.ToArray();
        }

        internal WorkoutSample[] Samples()
        {
            if (OffsetsMs is not { Length: > 0 } offsets) return [];
            var samples = new List<WorkoutSample>();
            var last = -1;
            for (var i = 0; i < Math.Min(MaxPoints, offsets.Length); i++)
            {
                if (offsets[i] is not int ms || ms <= last) continue;
                last = ms;
                double? At(double?[]? channel, double min, double max) =>
                    channel != null && i < channel.Length ? Valid(channel[i], min, max) : null;
                var lat = At(Latitude, -90, 90);
                var lon = At(Longitude, -180, 180);
                samples.Add(new(ms / 1000d, At(Distance, 0, 50_000_000), At(Elevation, -1000, 10_000),
                    At(HeartRate, 1, 254), At(Speed, 0, 150), At(Cadence, 0, 500), At(Power, 0, 10_000),
                    At(Temperature, -100, 100), lon != null ? lat : null, lat != null ? lon : null));
            }
            return samples.ToArray();
        }
    }
}
