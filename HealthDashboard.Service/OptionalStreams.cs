namespace HealthDashboard;

internal sealed partial class GoogleHealthClient
{
    private sealed record EventPoint(EventRecord? Electrocardiogram = null, EventRecord? IrregularRhythmNotification = null);
    private sealed record EventRecord(EventInterval Interval);
    private sealed record EventInterval(DateTimeOffset StartTime, DateTimeOffset? EndTime = null, CivilTime? CivilStartTime = null);
    private sealed record MindfulPoint(MindfulRecord MindfulnessSession);
    private sealed record MindfulRecord(EventInterval Interval, EventInterval[]? PauseIntervals = null);
    private sealed record MealPoint(Meal NutritionLog);
    private sealed record Meal(MealInterval Interval, string? MealType = null, MealEnergy? Energy = null);
    private sealed record MealInterval(CivilTime CivilStartTime);
    private sealed record MealEnergy(double Kcal);

    private async Task<Func<HealthDay, HealthDay>> ReadMealsAsync(string token, DateOnly first, DateOnly end, CancellationToken ct)
    {
        var url = ReconciledUrl("nutrition-log", "nutrition_log.interval.civil_start_time", first, end)
            + "&fields=nextPageToken,dataPoints(nutritionLog(interval(civilStartTime),mealType,energy(kcal)))";
        var meals = new Dictionary<string, double>?[end.DayNumber - first.DayNumber];
        await ReadPagesAsync<MealPoint>(token, page => GetPage(url, page), point =>
        {
            var meal = point.NutritionLog;
            var day = meal.Interval.CivilStartTime.Date.ToDateOnly();
            if (day < first || day >= end || Value(meal.Energy?.Kcal) is not { } kcal) return;
            var category = meal.MealType switch
            {
                "BREAKFAST" => "Breakfast",
                "LUNCH" => "Lunch",
                "DINNER" => "Dinner",
                "BEFORE_BREAKFAST" or "BEFORE_LUNCH" or "BEFORE_DINNER" or "AFTER_DINNER" or "SNACK" => "Snacks",
                _ => "Other"
            };
            var totals = meals[day.DayNumber - first.DayNumber] ??= [];
            totals[category] = Finite(totals.GetValueOrDefault(category) + kcal)!.Value;
        }, ct);
        return day => day with { MealCalories = meals[day.Date.DayNumber - first.DayNumber] };
    }

    private async Task<Func<HealthDay, HealthDay>> ReadEventsAsync(string token, bool ecg, DateOnly first, DateOnly end,
        TimeZoneInfo zone, CancellationToken ct)
    {
        var type = ecg ? "electrocardiogram" : "irregular-rhythm-notification";
        var field = ecg ? "electrocardiogram" : "irregularRhythmNotification";
        var filter = ecg
            ? FormattableString.Invariant($"electrocardiogram.interval.start_time >= \"{MidnightUtc(first, zone):yyyy-MM-ddTHH:mm:ssZ}\"")
            : FormattableString.Invariant($"irregular_rhythm_notification.interval.civil_start_time >= \"{first:yyyy-MM-dd}\" AND irregular_rhythm_notification.interval.civil_start_time < \"{end:yyyy-MM-dd}\"");
        var url = $"users/me/dataTypes/{type}/dataPoints?filter={Uri.EscapeDataString(filter)}" +
            $"&fields=nextPageToken,dataPoints({field}(interval(startTime,civilStartTime)))";
        var counts = new Dictionary<DateOnly, int>();
        await ReadPagesAsync<EventPoint>(token, page => GetPage(url, page), point =>
        {
            var time = (ecg ? point.Electrocardiogram : point.IrregularRhythmNotification)?.Interval ?? throw InvalidResponse();
            var date = !ecg && time.CivilStartTime != null ? time.CivilStartTime.Date.ToDateOnly()
                : DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(time.StartTime, zone).DateTime);
            if (date >= first && date < end)
                counts[date] = counts.GetValueOrDefault(date) + 1;
        }, ct);
        return day =>
        {
            double? count = counts.TryGetValue(day.Date, out var n) ? n : null;
            return ecg ? day with { EcgCount = count } : day with { IrregularRhythmCount = count };
        };
    }

    private async Task<Func<HealthDay, HealthDay>> ReadMindfulnessAsync(string token, DateOnly first, DateOnly end, CancellationToken ct)
    {
        var url = "/v4beta/" + ReconciledUrl("mindfulness-session", "mindfulness_session.interval.civil_start_time", first, end)
            + "&fields=nextPageToken,dataPoints(mindfulnessSession(interval(startTime,endTime,civilStartTime),pauseIntervals))";
        var minutes = new Dictionary<DateOnly, double>();
        await ReadPagesAsync<MindfulPoint>(token, page => GetPage(url, page), point =>
        {
            var session = point.MindfulnessSession;
            var interval = session.Interval;
            var day = interval.CivilStartTime?.Date.ToDateOnly() ?? throw InvalidResponse();
            if (day < first || day >= end) return;
            var until = interval.EndTime ?? throw InvalidResponse();
            var cursor = interval.StartTime;
            if (cursor > until) throw InvalidResponse();
            var total = TimeSpan.Zero;
            foreach (var pause in (session.PauseIntervals ?? []).OrderBy(p => p.StartTime))
            {
                if (pause.StartTime > until) break;
                var resume = pause.EndTime ?? until;
                if (resume < pause.StartTime) throw InvalidResponse();
                if (pause.StartTime > cursor) total += pause.StartTime - cursor;
                if (resume > cursor) cursor = resume;
            }
            if (cursor < until) total += until - cursor;
            minutes[day] = minutes.GetValueOrDefault(day) + total.TotalMinutes;
        }, ct);
        return day => day with { MindfulMinutes = minutes.TryGetValue(day.Date, out var n) ? n : null };
    }
}
