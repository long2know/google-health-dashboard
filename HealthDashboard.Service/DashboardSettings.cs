using System.Text.RegularExpressions;

namespace HealthDashboard;

internal sealed class DashboardSettings
{
    internal const string DefaultOrigin = "https://apps.long2know.com";
    internal const string DefaultPath = "/health-dashboard";
    internal const string Callback = "/oauth/google/callback";

    internal string Origin { get; }
    internal string Mount { get; }
    internal string RedirectUri => Origin + Mount + Callback;
    internal string SqlitePath { get; }
    internal HashSet<string> AllowedEmails { get; }
    internal string? ClientId { get; }
    internal string? ClientSecret { get; }
    internal byte[]? EncryptionKey { get; }
    internal int SyncMinutes { get; }
    internal const int MaxSyncLookbackDays = 30;
    internal int SyncLookbackDays { get; }
    internal int SyncTimeoutSeconds { get; }
    internal int GoogleTimeoutSeconds { get; }
    internal string WithingsRedirectUri => Origin + Mount + "/oauth/withings/callback";
    internal string? WithingsClientId { get; }
    internal string? WithingsClientSecret { get; }
    internal bool WithingsConfigured => WithingsClientId != null && WithingsClientSecret != null;
    internal string? TrustedEndurainBaseUrl { get; }
    internal bool Configured => ClientId != null && ClientSecret != null && EncryptionKey != null && AllowedEmails.Count > 0;

    internal bool Allows(string email) => AllowedEmails.Contains("*") || AllowedEmails.Contains(email);

    internal DashboardSettings(IConfiguration config)
    {
        var section = config.GetSection("HealthDashboard");
        var legacy = config.GetSection("GoogleHealthDashboard");
        string? Value(string name) => (section[name] ?? legacy[name])?.Trim() is { Length: > 0 } value ? value : null;
        int Number(string name, int fallback) => section.GetValue<int?>(name) ?? legacy.GetValue(name, fallback);
        var address = Value("BaseUrl") ?? DefaultPath;
        if (address.StartsWith('/'))
            address = DefaultOrigin + address;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            !(uri.Scheme == "https" || (uri.Scheme == "http" && uri.IsLoopback)) ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0 ||
            !Regex.IsMatch(uri.AbsolutePath, @"\A(?:/[a-zA-Z0-9_-]+)*/?\z") ||
            address.Contains('\\') || address.Contains("/.") || address.Contains('%'))
            throw new InvalidOperationException("BaseUrl must be a mount path or an absolute HTTPS URL (HTTP only for localhost).");
        Origin = uri.GetLeftPart(UriPartial.Authority);
        Mount = uri.AbsolutePath.TrimEnd('/');
        SqlitePath = Path.GetFullPath(Value("SqlitePath") ?? "data/health-dashboard.sqlite");
        // Keep the original database and any SQLite sidecars together on an existing /data mount.
        if (Path.GetFileName(SqlitePath) == "health-dashboard.sqlite" && !File.Exists(SqlitePath))
        {
            var previous = Path.Combine(Path.GetDirectoryName(SqlitePath)!, "google-health-dashboard.sqlite");
            if (File.Exists(previous)) SqlitePath = previous;
        }
        AllowedEmails = (Value("Google:AllowedEmails") ?? "").Split(',',
            StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        ClientId = Value("Google:ClientId");
        ClientSecret = Value("Google:ClientSecret");
        WithingsClientId = Value("Withings:ClientId");
        WithingsClientSecret = Value("Withings:ClientSecret");
        if (Value("EncryptionKey") is { } encoded)
            EncryptionKey = ParseEncryptionKey(encoded);
        SyncMinutes = Number("SyncMinutes", 60);
        if (SyncMinutes != 0 && SyncMinutes is < 15 or > 1440)
            throw new InvalidOperationException("SyncMinutes must be 0 (manual only) or between 15 and 1440.");
        SyncLookbackDays = Number("SyncLookbackDays", 7);
        if (SyncLookbackDays is < 0 or > MaxSyncLookbackDays)
            throw new InvalidOperationException($"SyncLookbackDays must be between 0 and {MaxSyncLookbackDays}.");
        SyncTimeoutSeconds = Number("SyncTimeoutSeconds", 240);
        GoogleTimeoutSeconds = Number("Google:TimeoutSeconds", 30);
        if (SyncTimeoutSeconds is < 30 or > 900 || GoogleTimeoutSeconds is < 5 or > 120 || GoogleTimeoutSeconds >= SyncTimeoutSeconds)
            throw new InvalidOperationException("SyncTimeoutSeconds must be 30–900, and Google:TimeoutSeconds must be 5–120 and shorter than the sync timeout.");
        TrustedEndurainBaseUrl = Value("Endurain:TrustedBaseUrl")?.TrimEnd('/');
        if (TrustedEndurainBaseUrl is { } addressOverride && (!WorkoutLinks.IsEndurainAddress(addressOverride)
            || !addressOverride.StartsWith("https://", StringComparison.Ordinal)))
            throw new InvalidOperationException("Endurain:TrustedBaseUrl must be the HTTPS root of your Endurain site.");
    }

    private static byte[] ParseEncryptionKey(string encoded)
    {
        const int keyBytes = 32;
        if (encoded.Length == keyBytes * 2 && encoded.All(char.IsAsciiHexDigit))
            return Convert.FromHexString(encoded);

        var key = new byte[keyBytes];
        if (Convert.TryFromBase64String(encoded, key, out var written) && written == keyBytes)
            return key;
        throw new InvalidOperationException("EncryptionKey must be 32 bytes encoded as 64 hexadecimal characters or Base64.");
    }
}
