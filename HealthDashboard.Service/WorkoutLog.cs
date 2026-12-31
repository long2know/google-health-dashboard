namespace HealthDashboard;

internal sealed record WorkoutLog(HealthDay[] Days, Dictionary<string, EndurainSession> Details, int Matched)
{
    internal static WorkoutLog Build(HealthAccount account, DateOnly oldest, DateOnly today)
    {
        var firstScale = today.AddDays(1 - account.WithingsDays);
        var days = account.Days.Where(day => day.Date <= today &&
            (day.Date >= oldest || day.Date >= firstScale && day.Withings != null))
            .Select(day => day.Date < oldest ? new HealthDay(day.Date) { Withings = day.Withings }
                : day.Date < firstScale && day.Withings != null ? day with { Withings = null } : day).ToArray();
        if (account.Endurain is not { } connection || account.EndurainSync == null) return new(days, [], 0);
        var firstActivity = today.AddDays(1 - account.EndurainDays);
        var source = account.ImportedActivities.Where(s => s.Date >= firstActivity && s.Date <= today).ToDictionary(s => s.Id);
        var details = new Dictionary<string, EndurainSession>(StringComparer.Ordinal);
        var claims = new Dictionary<string, (EndurainSession Session, string Method)>(StringComparer.Ordinal);
        var claimed = new HashSet<Guid>();
        var prefix = connection.BaseUrl + "/activity/";
        var byStrava = source.Values.Where(s => s.Strava != null).ToLookup(s => s.Strava!, StringComparer.Ordinal);
        var byTime = source.Values.Where(s => s.Workout.StartTime != null)
            .ToLookup(s => s.Workout.StartTime!.Value.ToUnixTimeSeconds() / 90);
        var google = days.SelectMany(day => day.Workouts ?? []).Where(w => w.Id != null).ToArray();

        WorkoutLinks? Links(WorkoutSummary workout) => account.WorkoutLinks?.GetValueOrDefault(workout.Id!);

        IEnumerable<EndurainSession> Direct(WorkoutSummary workout)
        {
            if (Links(workout) is not { Separate: false, Endurain: { } url } links ||
                !url.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(url[prefix.Length..], "D", out var id) ||
                !source.TryGetValue(id, out var session)) yield break;
            if (links.Strava == null || session.Strava == null || links.Strava == session.Strava) yield return session;
        }

        IEnumerable<EndurainSession> Automatic(WorkoutSummary workout)
        {
            if (Links(workout) != null || workout.StartTime is not { } start) yield break;
            var bucket = start.ToUnixTimeSeconds() / 90;
            for (var i = bucket - 1; i <= bucket + 1; i++)
                foreach (var session in byTime[i])
                    if (EndurainClient.Matches(session, workout)) yield return session;
        }

        void Match(string method, Func<WorkoutSummary, IEnumerable<EndurainSession>> candidates)
        {
            // Consider every edge before deciding: two Google records can both have the same sole candidate.
            var proposals = google.Where(w => !claims.ContainsKey(w.Id!))
                .Select(w => (Id: w.Id!, Options: candidates(w).Where(s => !claimed.Contains(s.Id)).ToArray()))
                .Where(p => p.Options.Length > 0).ToArray();
            var counts = proposals.SelectMany(p => p.Options).CountBy(s => s.Id).ToDictionary();
            foreach (var (id, options) in proposals)
                if (options is [var single] && counts[single.Id] == 1)
                    claims[id] = (single, method);
            claimed.UnionWith(counts.Keys);
        }

        Match("link", Direct);
        Match("strava", w => Links(w) is { Separate: false, Endurain: null, Strava: { } url } ? byStrava[url] : []);
        Match("automatic", Automatic);
        var joined = claims.Values.Select(m => m.Session.Id).ToHashSet();
        var standalone = source.Values.Where(s => !joined.Contains(s.Id)).ToLookup(s => s.Date);
        var calendar = days.ToDictionary(day => day.Date);
        foreach (var date in standalone.Select(g => g.Key)) calendar.TryAdd(date, new HealthDay(date));
        foreach (var day in calendar.Values)
        {
            var workouts = new List<WorkoutSummary>();
            foreach (var googleWorkout in day.Workouts ?? [])
            {
                if (googleWorkout.Id != null && claims.TryGetValue(googleWorkout.Id, out var match))
                    workouts.Add(Combine(googleWorkout, match.Session, match.Method));
                else
                    workouts.Add(googleWorkout with { Source = "google" });
            }
            foreach (var session in standalone[day.Date])
                workouts.Add(Combine(session.Workout, session, null));
            if (workouts.Count > 0) calendar[day.Date] = GoogleHealthClient.WithWorkouts(day, workouts);
        }
        return new(calendar.Values.OrderBy(day => day.Date).ToArray(), details, claims.Count);

        WorkoutSummary Combine(WorkoutSummary primary, EndurainSession session, string? method)
        {
            details[primary.Id!] = session;
            var imported = session.Workout;
            return primary with
            {
                Source = method == null ? "endurain" : "both",
                SourceLinks = new WorkoutLinks(session.Strava, prefix + session.Id.ToString("D")),
                EndurainName = session.Name, Match = method,
                DistanceMeters = primary.DistanceMeters ?? imported.DistanceMeters,
                Calories = primary.Calories ?? imported.Calories,
                ElevationGainMeters = primary.ElevationGainMeters ?? imported.ElevationGainMeters,
                AverageBpm = primary.AverageBpm ?? imported.AverageBpm,
                EndurainAverageBpm = method == null ? null : imported.AverageBpm,
                MaxBpm = primary.MaxBpm ?? imported.MaxBpm,
                ActiveSeconds = primary.ActiveSeconds ?? imported.ActiveSeconds,
                ElapsedSeconds = primary.ElapsedSeconds ?? imported.ElapsedSeconds,
                HasGps = primary.HasGps == true || imported.HasGps == true ? true : primary.HasGps
            };
        }
    }
}
