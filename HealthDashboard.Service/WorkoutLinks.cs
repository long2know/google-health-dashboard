using System.Text.RegularExpressions;

namespace HealthDashboard;

internal sealed record WorkoutLinks(string? Strava, string? Endurain, bool Separate = false)
{
    internal static bool IsEndurainAddress(string value) =>
        value.Length <= 512 && Uri.TryCreate(value, UriKind.Absolute, out var url) &&
        (url.Scheme == "https" || url.Scheme == "http" && url.IsLoopback) &&
        url.UserInfo.Length == 0 && url.Query.Length == 0 && url.Fragment.Length == 0 &&
        url.AbsoluteUri.TrimEnd('/') == value && !value.Contains('\\') &&
        Regex.IsMatch(url.AbsolutePath, @"\A(?:/[a-zA-Z0-9_-]+)*/?\z");

    internal bool IsValid()
    {
        const string prefix = "https://www.strava.com/activities/";
        if (Strava != null && (!Strava.StartsWith(prefix, StringComparison.Ordinal) || !StravaActivity.ValidId(Strava[prefix.Length..])))
            return false;
        if (Endurain == null) return true;
        if (!IsEndurainAddress(Endurain)) return false;
        var parts = new Uri(Endurain).Segments;
        return parts is [.., "activity/", var id] &&
            (Guid.TryParseExact(id, "D", out _) || Regex.IsMatch(id, @"\A[1-9][0-9]{0,18}\z"));
    }
}
