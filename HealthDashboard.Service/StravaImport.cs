using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Unicode;

namespace HealthDashboard;

internal static class StravaImport
{
    private const int MaxActivities = 20_000, MaxColumns = 256, MaxFieldLength = 64 * 1024;
    private static readonly string[] IsoDates = ["yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"];
    private static readonly string[] CsvDates = ["MMM d, yyyy, h:mm:ss tt", "MMM d, yyyy, H:mm:ss", "d MMM yyyy, H:mm:ss"];
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        AllowDuplicateProperties = false
    };

    private sealed record Activity(string StravaId, string Title, string Type, string Start, bool Trainer = false,
        double? Distance = null, double? Duration = null, double? Elevation = null);

    internal static IReadOnlyList<StravaActivity> Read(ReadOnlyMemory<byte> data)
    {
        var bytes = data.Span;
        if (bytes.StartsWith(Encoding.UTF8.Preamble)) bytes = bytes[Encoding.UTF8.Preamble.Length..];
        bytes = bytes.TrimStart(" \t\r\n"u8);
        if (bytes.IsEmpty || bytes.Contains((byte)0) || !Utf8.IsValid(bytes)) throw Invalid();
        if (bytes[0] != '[') return ReadCsv(Encoding.UTF8.GetString(bytes));
        try { return ReadJson(bytes); }
        catch (JsonException) { throw Invalid(); }
    }

    private static IReadOnlyList<StravaActivity> ReadJson(ReadOnlySpan<byte> bytes)
    {
        var rows = new List<StravaActivity>();
        var reader = new Utf8JsonReader(bytes, new JsonReaderOptions { MaxDepth = 16 });
        if (!reader.Read() || reader.TokenType != JsonTokenType.StartArray) throw Invalid();
        while (reader.Read() && reader.TokenType != JsonTokenType.EndArray)
        {
            if (reader.TokenType != JsonTokenType.StartObject || rows.Count == MaxActivities) throw Invalid();
            var item = JsonSerializer.Deserialize<Activity>(ref reader, Json) ?? throw Invalid();
            if (!DateTimeOffset.TryParseExact(item.Start, IsoDates, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal, out var start)) throw Invalid();
            rows.Add(new(item.StravaId, item.Title, item.Type, start, item.Distance, item.Duration,
                ElevationGainMeters: item.Elevation, Trainer: item.Trainer));
        }
        if (reader.TokenType != JsonTokenType.EndArray || reader.Read()) throw Invalid();
        return rows;
    }

    private static IReadOnlyList<StravaActivity> ReadCsv(ReadOnlySpan<char> text)
    {
        var header = ReadRow(ref text) ?? throw Invalid();
        int Column(string name, bool required = false) =>
            header.Index().Where(c => c.Item == name).Select(c => c.Index).ToArray() switch
            {
                [] when !required => -1,
                // Only the second Distance is in meters. Never guess the first column's display units.
                [_] when name == "Distance" => -1,
                [var only] => only,
                [_, var raw] when name is "Distance" or "Elapsed Time" or "Max Heart Rate" => raw,
                _ => throw Invalid()
            };

        var id = Column("Activity ID", true);
        var date = Column("Activity Date", true);
        var name = Column("Activity Name", true);
        var type = Column("Activity Type", true);
        var distance = Column("Distance");
        var moving = Column("Moving Time");
        var elapsed = Column("Elapsed Time");
        var elevation = Column("Elevation Gain");
        var average = Column("Average Heart Rate");
        var max = Column("Max Heart Rate");
        var calories = Column("Calories");
        var trainer = Column("Trainer");
        var rows = new List<StravaActivity>();
        while (ReadRow(ref text) is { } row)
        {
            if (rows.Count == MaxActivities || row.Length != header.Length ||
                !DateTimeOffset.TryParseExact(row[date], CsvDates, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowInnerWhite, out var start)) throw Invalid();
            var indoor = trainer >= 0 && row[trainer].ToLowerInvariant() switch
            {
                "" or "false" or "0" => false,
                "true" or "1" => true,
                _ => throw Invalid()
            };
            rows.Add(new(row[id], row[name], row[type], start, Number(distance), Number(moving), Number(elapsed),
                Number(elevation), Pulse(average), Pulse(max), Number(calories), indoor));

            double? Pulse(int index) => Number(index) is { } value && value != 0 ? value : null;

            double? Number(int index)
            {
                if (index < 0 || row[index] == "") return null;
                return double.TryParse(row[index], NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
                    double.IsFinite(value) ? value : throw Invalid();
            }
        }
        return rows;
    }

    private static string[]? ReadRow(ref ReadOnlySpan<char> text)
    {
        text = text.TrimStart("\r\n");
        if (text.IsEmpty) return null;
        var fields = new List<string>();
        while (true)
        {
            if (fields.Count == MaxColumns) throw Invalid();
            var quoted = text.StartsWith('"');
            if (quoted) text = text[1..];
            var end = 0;
            while (end < text.Length)
            {
                if (!quoted && text[end] is ',' or '\r' or '\n') break;
                if (text[end] == '"')
                {
                    if (!quoted || end + 1 == text.Length || text[end + 1] != '"') break;
                    end++;
                }
                end++;
            }
            if (end > MaxFieldLength || quoted && end == text.Length) throw Invalid();
            var field = text[..end].ToString();
            fields.Add(quoted ? field.Replace("\"\"", "\"") : field);
            text = text[(quoted ? end + 1 : end)..];
            if (text.IsEmpty || text[0] is '\r' or '\n') return fields.ToArray();
            if (text[0] != ',') throw Invalid();
            text = text[1..];
        }
    }

    private static InvalidDataException Invalid() => new("Invalid or unsupported Strava workout export.");
}
