namespace HealthDashboard;

internal sealed record ImportedWorkout(DateOnly Date, string Sport, WorkoutSummary Workout,
    string? Name, WorkoutLinks Links, EndurainSession? Endurain = null)
{
    internal string Id => Workout.Id!;
}

internal sealed record WorkoutLog(HealthDay[] Days, Dictionary<string, EndurainSession> Details, int Matched)
{
    internal static WorkoutLog Build(HealthAccount account, DateOnly today)
    {
        var days = account.Days.Where(day => day.Date <= today).ToArray();
        var strava = account.WorkoutProvider == "strava";
        if (!strava && (!account.UsesEndurain || account.EndurainSync == null)) return new(days, [], 0);
        var prefix = account.Endurain?.BaseUrl + "/activity/";
        var imports = strava ? account.StravaWorkouts : account.ImportedActivities.Select(session =>
            new ImportedWorkout(session.Date, session.Sport, session.Workout, session.Name,
                new(session.Strava, prefix + session.Id.ToString("D")), session));
        var source = imports.Where(s => s.Date <= today).ToDictionary(s => s.Id);
        var details = new Dictionary<string, EndurainSession>(StringComparer.Ordinal);
        var claims = new Dictionary<string, (ImportedWorkout Session, string Method)>(StringComparer.Ordinal);
        var claimed = new HashSet<string>(StringComparer.Ordinal);
        var byStrava = source.Values.Where(s => s.Links.Strava != null).ToLookup(s => s.Links.Strava!, StringComparer.Ordinal);
        var byTime = source.Values.Where(s => s.Workout.StartTime != null)
            .ToLookup(s => s.Workout.StartTime!.Value.ToUnixTimeSeconds() / 90);
        var google = days.SelectMany(day => day.Workouts ?? []).Where(w => w.Id != null).ToArray();

        WorkoutLinks? Links(WorkoutSummary workout) => account.WorkoutLinks?.GetValueOrDefault(workout.Id!);

        IEnumerable<ImportedWorkout> Direct(WorkoutSummary workout)
        {
            if (Links(workout) is not { Separate: false, Endurain: { } url } links ||
                !url.StartsWith(prefix, StringComparison.Ordinal) || !Guid.TryParseExact(url[prefix.Length..], "D", out var id) ||
                !source.TryGetValue($"endurain:{id:D}", out var session)) yield break;
            if (links.Strava == null || session.Links.Strava == null || links.Strava == session.Links.Strava) yield return session;
        }

        IEnumerable<ImportedWorkout> Automatic(WorkoutSummary workout)
        {
            if (Links(workout) is { } links && (!strava || links.Separate || links.Strava != null) ||
                workout.StartTime is not { } start) yield break;
            var bucket = start.ToUnixTimeSeconds() / 90;
            for (var i = bucket - 1; i <= bucket + 1; i++)
                foreach (var session in byTime[i])
                    if (WorkoutMatching.Matches(workout, session.Sport, session.Workout.StartTime, session.Workout.ElapsedSeconds,
                        session.Workout.ActiveSeconds, session.Workout.DistanceMeters)) yield return session;
        }

        void Match(string method, Func<WorkoutSummary, IEnumerable<ImportedWorkout>> candidates)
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

        if (!strava) Match("link", Direct);
        Match("strava", w => Links(w) is { Separate: false, Strava: { } url } links &&
            (strava || links.Endurain == null) ? byStrava[url] : []);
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

        WorkoutSummary Combine(WorkoutSummary primary, ImportedWorkout session, string? method)
        {
            if (session.Endurain != null) details[primary.Id!] = session.Endurain;
            var imported = session.Workout;
            return primary with
            {
                Source = strava ? (method == null ? "strava" : "google-strava") : (method == null ? "endurain" : "both"),
                SourceLinks = session.Links,
                EndurainName = session.Endurain?.Name, StravaName = strava ? session.Name : null, Match = method,
                DistanceMeters = primary.DistanceMeters ?? imported.DistanceMeters,
                Calories = primary.Calories ?? imported.Calories,
                ElevationGainMeters = primary.ElevationGainMeters ?? imported.ElevationGainMeters,
                AverageBpm = primary.AverageBpm ?? imported.AverageBpm,
                EndurainAverageBpm = strava || method == null ? null : imported.AverageBpm,
                MaxBpm = primary.MaxBpm ?? imported.MaxBpm,
                ActiveSeconds = primary.ActiveSeconds ?? imported.ActiveSeconds,
                ElapsedSeconds = primary.ElapsedSeconds ?? imported.ElapsedSeconds,
                HasGps = primary.HasGps == true || imported.HasGps == true ? true : primary.HasGps
            };
        }
    }
}
