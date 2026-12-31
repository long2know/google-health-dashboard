using System.Net;
using System.Text.Json;

namespace HealthDashboard;

internal sealed record EndurainSession(Guid Id, DateOnly Date, string Sport, WorkoutSummary Workout,
    string? Name, string? Strava);

internal sealed record EndurainChanges(string Cursor, bool HasMore, IReadOnlyDictionary<Guid, EndurainSession?> Changes);

internal sealed record EndurainZone(int Number, string? Range, int Seconds);

internal sealed record EndurainActivity(
    WorkoutLinks Links, WorkoutSample[] Samples, string? Name, string? Location, double? AverageBpm, double? MaxBpm,
    double? ElevationGainMeters, double? ElevationLossMeters, double? AverageSpeedMps, double? MaxSpeedMps,
    double? AverageCadence, double? MaxCadence, double? AveragePowerWatts, double? MaxPowerWatts, EndurainZone[] Zones);

internal sealed class EndurainClient(HttpClient http)
{
    private const int MaxPages = 4, PageSize = 50, MaxPoints = 2400, MaxBytes = 1024 * 1024;
    private const int HistoryPageSize = 200, MaxHistoryPages = 100, ChangePageSize = 100;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    internal Task VerifyAsync(EndurainConnection connection, CancellationToken ct) =>
        ReadPageAsync(connection, 1, 1, "", ct);

    internal async Task<EndurainChanges> ReadChangesAsync(EndurainConnection connection, string? cursor,
        TimeZoneInfo zone, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (cursor != null && !ValidCursor(cursor)) throw InvalidPage();
        var path = $"sync?types=activity&num_records={ChangePageSize}";
        if (cursor != null) path += "&cursor=" + Uri.EscapeDataString(cursor);
        var page = await ReadAsync<ChangePage>(connection, path, ct);
        if (page == null || page.Changes.Length > ChangePageSize || page.HasMore && page.Changes.Length == 0 ||
            !ValidCursor(page.NextCursor) || page.NextCursor == cursor) throw InvalidPage();

        var changes = new Dictionary<Guid, EndurainSession?>();
        foreach (var change in page.Changes)
        {
            if (change == null || change.Type != "activity" || change.Id == Guid.Empty ||
                change.Record != null && change.Record.Id != change.Id) throw InvalidPage();
            // Changes arrive oldest first. A leg is represented by its parent, never by a second workout.
            changes[change.Id] = change.Record is { ParentActivityId: null } row ? row.Session(connection, zone) : null;
        }
        return new(page.NextCursor, page.HasMore, changes);

        bool ValidCursor(string value) => value.Length is > 0 and <= 2048 && !value.Any(c => c is < '!' or > '~') &&
            !value.Contains(connection.ApiKey, StringComparison.Ordinal);
    }

    internal async Task<IReadOnlyList<EndurainSession>> ReadHistoryAsync(EndurainConnection connection,
        DateOnly from, DateOnly through, TimeZoneInfo zone, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        ArgumentOutOfRangeException.ThrowIfLessThan(through, from);
        var range = DateRange(from, through);
        var sessions = new List<EndurainSession>();
        var ids = new HashSet<Guid>();
        (int Total, int Size)? snapshot = null;
        for (var number = 1; number <= MaxHistoryPages; number++)
        {
            var page = await ReadPageAsync(connection, HistoryPageSize, number, range, ct);
            // The owner list is offset-paged. num_records is the page size, not the last page's item count.
            if (page.Page != number || page.Total is not int total || page.NumRecords is not int size ||
                size is < 1 or > HistoryPageSize || total > size * MaxHistoryPages)
                throw InvalidPage();
            snapshot ??= (total, size);
            if (snapshot != (total, size) || page.Items.Length != Math.Min(size, total - ids.Count) ||
                page.Next != (number * size < total ? number + 1 : (int?)null))
                throw InvalidPage();

            foreach (var row in page.Items)
            {
                if (row == null || row.Id == Guid.Empty || !ids.Add(row.Id)) throw InvalidPage();
                if (row.ParentActivityId != null) continue;
                var session = row.Session(connection, zone);
                if (session.Date >= from && session.Date <= through) sessions.Add(session);
            }
            if (page.Next == null) return sessions;
        }
        throw InvalidPage();
    }

    internal static bool Matches(EndurainSession session, WorkoutSummary google) =>
        Summary.Matches(google, session.Sport, session.Workout.StartTime, session.Workout.ElapsedSeconds,
            session.Workout.ActiveSeconds, session.Workout.DistanceMeters);

    internal async Task<EndurainActivity> ReadActivityAsync(EndurainConnection connection, EndurainSession session,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (session.Id == Guid.Empty) throw new InvalidDataException("Invalid Endurain activity.");
        var detail = await ReadAsync<Summary>(connection, $"activities/{session.Id:D}", ct);
        if (detail?.Id != session.Id) throw new InvalidDataException("Invalid Endurain activity.");
        var strava = detail.StravaUrl ?? (new WorkoutLinks(session.Strava, null).IsValid() ? session.Strava : null);
        return await ReadStreamsAsync(connection, detail with { Name = detail.Name ?? session.Name }, strava, ct);
    }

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

        var range = DateRange(date, date);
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
            var detail = await OptionalAsync<Summary>(connection, $"activities/{match.Id:D}", ct);
            if (detail?.Id == match.Id) original = detail.StravaUrl;
        }
        if (strava != null && original != strava) return null;
        return await ReadStreamsAsync(connection, match, original, ct);
    }

    // Both API bounds are inclusive in each activity's zone (UTC if absent). Pad for the account-zone fallback.
    private static string DateRange(DateOnly from, DateOnly through) =>
        FormattableString.Invariant($"&start_date={from.AddDays(-1):yyyy-MM-dd}&end_date={through.AddDays(1):yyyy-MM-dd}");

    private async Task<EndurainActivity> ReadStreamsAsync(EndurainConnection connection, Summary match, string? original,
        CancellationToken ct)
    {
        var streams = await OptionalAsync<Streams>(connection, $"activities/{match.Id:D}/streams?max_points={MaxPoints}", ct);
        var place = Text(match.City, connection) ?? Text(match.Town, connection);
        var country = Text(match.Country, connection);
        var location = place != null && country != null ? $"{place}, {country}" : place ?? country;
        return new(new(original, $"{connection.BaseUrl}/activity/{match.Id:D}"), streams?.Samples() ?? [],
            Text(match.Name, connection), location, Valid(match.AverageHr, 1, 254), Valid(match.MaxHr, 1, 254),
            Valid(match.ElevationGain, 0, 1_000_000), Valid(match.ElevationLoss, 0, 1_000_000),
            Valid(match.AverageSpeed, 0, 150), Valid(match.MaxSpeed, 0, 150),
            Valid(match.AverageCad, 0, 500), Valid(match.MaxCad, 0, 500),
            Valid(match.AveragePower, 0, 10_000), Valid(match.MaxPower, 0, 10_000), streams?.Zones() ?? []);
    }

    private static string? Text(string? value, EndurainConnection connection) =>
        value?.Trim() is { Length: > 0 and <= 250 } text &&
        !text.Any(char.IsControl) && !text.Contains(connection.ApiKey, StringComparison.Ordinal) ? text : null;

    private async Task<T?> OptionalAsync<T>(EndurainConnection connection, string path, CancellationToken ct) where T : class
    {
        try { return await ReadAsync<T>(connection, path, ct); }
        catch (Exception e) when (!ct.IsCancellationRequested && e is HttpRequestException or IOException or OperationCanceledException)
        {
            return null;
        }
    }

    private async Task<ActivityPage> ReadPageAsync(EndurainConnection connection, int size, int number, string range,
        CancellationToken ct)
    {
        var page = await ReadAsync<ActivityPage>(connection, $"activities?num_records={size}&page_number={number}{range}", ct);
        if (page == null || page.Items.Length > size || page.Page != null && page.Page != number || page.Total < 0)
            throw InvalidPage();
        return page;
    }

    private static InvalidDataException InvalidPage() => new("Invalid Endurain activity page.");

    private async Task<T?> ReadAsync<T>(EndurainConnection connection, string path, CancellationToken ct) where T : class
    {
        if (!connection.BaseUrl.StartsWith("https://", StringComparison.Ordinal) ||
            !WorkoutLinks.IsEndurainAddress(connection.BaseUrl) || string.IsNullOrWhiteSpace(connection.ApiKey) ||
            connection.ApiKey.Any(char.IsControl)) throw new InvalidDataException("Invalid Endurain connection.");
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{connection.BaseUrl}/api/v1/{path}");
        request.Headers.Add("X-API-Key", connection.ApiKey);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Endurain request failed.", null, response.StatusCode);
        await response.Content.LoadIntoBufferAsync(MaxBytes, ct);
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        try { return await JsonSerializer.DeserializeAsync<T>(stream, Json, ct); }
        catch (JsonException) { return null; }
    }

    private static double? Valid(double? value, double min, double max) => value >= min && value <= max ? value : null;

    private sealed record ActivityPage(Summary?[] Items, int? Page = null, int? Total = null, int? Next = null,
        int? NumRecords = null);
    private sealed record ChangePage(Change?[] Changes, string NextCursor, bool HasMore);
    // Required even though nullable: an omitted record must not be interpreted as a deletion.
    private sealed record Change(string Type, Guid Id, Summary? Record);
    private sealed record Source(string? Kind = null, string? ExternalId = null);

    private sealed record Summary(Guid Id, string? ActivityType = null, DateTime? StartTime = null,
        double? TotalElapsedTime = null, double? TotalTimerTime = null, double? Distance = null,
        JsonElement StravaActivityId = default,
        string? Name = null, string? City = null, string? Town = null, string? Country = null,
        double? AverageHr = null, double? MaxHr = null, double? ElevationGain = null, double? ElevationLoss = null,
        double? AverageSpeed = null, double? MaxSpeed = null, double? AverageCad = null, double? MaxCad = null,
        double? AveragePower = null, double? MaxPower = null, Source?[]? Sources = null,
        string? Timezone = null, DateTime? EndTime = null, double? Calories = null, double? Pace = null,
        Guid? ParentActivityId = null)
    {
        internal string? StravaUrl
        {
            get
            {
                const string root = "https://www.strava.com/activities/";
                var direct = StravaActivityId.ValueKind switch
                {
                    JsonValueKind.Number => StravaActivityId.GetRawText(),
                    JsonValueKind.String => StravaActivityId.GetString(),
                    _ => null
                };
                if (ValidId(direct)) return root + direct;
                var ids = Sources?.Where(source => source?.Kind == "strava").Select(source => source!.ExternalId)
                    .Where(ValidId).Distinct().Take(2).ToArray();
                return ids is [var id] ? root + id : null;

                static bool ValidId(string? value) => WorkoutSummary.IsId(value) && value![0] != '0';
            }
        }

        private static DateTimeOffset? Instant(DateTime? stamp) =>
            stamp is { Kind: not DateTimeKind.Unspecified } value ? value.ToUniversalTime() : null;

        internal EndurainSession Session(EndurainConnection connection, TimeZoneInfo zone)
        {
            if (StartTime is not DateTime start || ActivityType is not { Length: > 0 and <= 64 } sport ||
                sport.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '_'))
                throw InvalidPage();

            var instant = Instant(start);
            if (Timezone is { Length: > 0 and <= 250 } && TimeZoneInfo.TryFindSystemTimeZoneById(Timezone, out var recorded))
                zone = recorded;
            // An offsetless timestamp can place a session on a calendar but cannot identify a Google recording.
            var local = instant is { } at ? TimeZoneInfo.ConvertTime(at, zone).DateTime : start;
            var elapsed = TotalElapsedTime ?? (Instant(EndTime) - instant)?.TotalSeconds;
            var workout = new WorkoutSummary(WorkoutType(sport), local.Hour * 60 + local.Minute,
                Valid(TotalTimerTime, 0, 1_209_600), Valid(elapsed, 0, 1_209_600), Valid(Distance, 0, 50_000_000),
                Valid(Calories, 0, 1_000_000), Valid(AverageHr, 1, 254), null, Valid(ElevationGain, 0, 1_000_000),
                Valid(Pace, 0, 60) * 1000, Valid(AverageSpeed, 0, 150) * 3.6, Valid(AverageCad, 0, 500),
                null, null, null, null, null, null, null, null, null, null, null)
            {
                Id = $"endurain:{Id:D}", StartTime = instant, MaxBpm = Valid(MaxHr, 1, 254)
            };
            return new(Id, DateOnly.FromDateTime(local), sport, workout, Text(Name, connection), StravaUrl);
        }

        private static string WorkoutType(string sport) => sport switch
        {
            "run" or "virtual_run" => "RUNNING",
            "treadmill_run" => "TREADMILL",
            "ride" or "commuting_ride" or "mixed_surface_ride" or "virtual_ride" => "BIKING",
            "indoor_ride" => "STATIONARY_BIKE",
            "gravel_ride" => "GRAVEL_BIKING",
            "mtb_ride" => "MOUNTAIN_BIKE",
            "ebike_ride" or "ebike_mountain_ride" => "ELECTRIC_BIKE",
            "walk" or "indoor_walk" => "WALKING",
            "hike" => "HIKING",
            "lap_swimming" => "SWIMMING_POOL",
            "open_water_swimming" => "SWIMMING_OPEN_WATER",
            "alpine_ski" => "DOWNHILL_SKI",
            "nordic_ski" => "CROSS_COUNTRY_SKI",
            "snowboard" => "SNOWBOARDING",
            "snow_shoeing" => "SNOWSHOEING",
            "jump_rope" => "JUMPING_ROPE",
            _ => sport.ToUpperInvariant()
        };

        internal bool Matches(WorkoutSummary workout) =>
            Matches(workout, ActivityType, Instant(StartTime), TotalElapsedTime, TotalTimerTime, Distance);

        internal static bool Matches(WorkoutSummary workout, string? sport, DateTimeOffset? start,
            double? elapsed, double? timer, double? meters)
        {
            if (workout.StartTime is not { } expected || start == null ||
                Math.Abs((start.Value - expected).TotalSeconds) > 90 || !Compatible(sport, workout))
                return false;

            var duration = workout.ElapsedSeconds is > 0 && elapsed is > 0
                ? Close(workout.ElapsedSeconds, elapsed, 20)
                : Close(workout.DurationSeconds, timer ?? elapsed, 20);
            var distance = Close(workout.DistanceMeters, meters, 50);
            return (duration == true || distance == true) && duration != false && distance != false;

            static bool? Close(double? expected, double? actual, double tolerance) =>
                expected is > 0 && actual is > 0
                    ? Math.Abs(expected.Value - actual.Value) <= Math.Max(tolerance, expected.Value * .05) : null;
        }

        private static bool Compatible(string? sport, WorkoutSummary workout) => sport switch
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
                => sport.Equals(workout.Type, StringComparison.OrdinalIgnoreCase),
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
