using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Xml;
using System.Xml.Linq;

namespace GoogleHealthDashboard;

internal sealed record WorkoutRoute(double[][][] Segments)
{
    private const int MaxBytes = 32 * 1024 * 1024;

    internal static Task<WorkoutRoute> ReadAsync(HttpClient http, string accessToken, string id, CancellationToken ct) =>
        ReadTcxAsync(http, accessToken, id, null, ct);

    internal static async Task<WorkoutRoute> ReadTcxAsync(HttpClient http, string accessToken, string id,
        TcxSamples? samples, CancellationToken ct)
    {
        if (!WorkoutSummary.IsId(id)) throw new ArgumentException("Invalid exercise ID.", nameof(id));
        var url = $"users/me/dataTypes/exercise/dataPoints/{id}:exportExerciseTcx?alt=media";
        if (samples != null) url += "&partialData=true";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound) return new([]);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(MaxBytes, ct);
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        return Parse(stream, samples, ct);
    }

    private static WorkoutRoute Parse(Stream stream, TcxSamples? samples, CancellationToken ct)
    {
        using var reader = XmlReader.Create(stream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = MaxBytes,
            IgnoreComments = true, IgnoreWhitespace = true
        });
        if (reader.MoveToContent() != XmlNodeType.Element || reader.LocalName != "TrainingCenterDatabase")
            throw new InvalidDataException("Not a TCX file.");
        XNamespace ns = reader.NamespaceURI;
        var tracks = new List<List<double[]>>();
        List<double[]>? segment = null;
        var trackDepth = -1;
        var points = 0;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.NamespaceURI != ns.NamespaceName) continue;
            if (reader.LocalName == "Track")
            {
                segment = null;
                samples?.NewTrack();
                trackDepth = reader.IsStartElement() && !reader.IsEmptyElement ? reader.Depth : -1;
            }
            if (trackDepth < 0 || reader.Depth != trackDepth + 1 || reader.NodeType != XmlNodeType.Element ||
                reader.LocalName != "Trackpoint") continue;

            if (++points > 150_000) throw new InvalidDataException("Too many TCX samples.");
            using var subtree = reader.ReadSubtree();
            var point = XElement.Load(subtree);
            var position = point.Element(ns + "Position");
            if (!Coordinate(position, "LatitudeDegrees", 90, out var lat) ||
                !Coordinate(position, "LongitudeDegrees", 180, out var lon))
            {
                samples?.Add(point, null, null);
                segment = null;
                continue;
            }
            samples?.Add(point, lat, lon);
            segment ??= [];
            if (segment.Count != 0 && segment[^1][0] == lat && segment[^1][1] == lon) continue;
            segment.Add([lat, lon]);
            if (segment.Count == 2) tracks.Add(segment);
            if (tracks.Count > 512) throw new InvalidDataException("Too many route samples.");
        }

        // Bound the map payload while retaining both endpoints of each track and gaps between tracks.
        var budget = 4096 - 2 * tracks.Count;
        var interior = tracks.Sum(track => track.Count - 2);
        var stride = Math.Max(1, (interior + budget - 1) / budget);
        return new(tracks.Select(track => track.Where((_, i) => i % stride == 0 || i == track.Count - 1).ToArray()).ToArray());

        bool Coordinate(XElement? position, string name, double limit, out double value) =>
            double.TryParse(position?.Element(ns + name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && Math.Abs(value) <= limit;
    }
}

internal sealed class TcxSamples(WorkoutSummary workout, bool metrics)
{
    private DateTimeOffset? start = workout.StartTime;
    private WorkoutSample? previous;
    internal List<WorkoutSample> Points { get; } = [];

    internal void NewTrack() => previous = null;

    internal void Add(XElement point, double? latitude, double? longitude)
    {
        var prior = previous;
        previous = null;
        var ns = point.Name.Namespace;
        var timestamp = point.Element(ns + "Time")?.Value;
        if (timestamp == null || !timestamp.Contains('T') || !DateTimeOffset.TryParse(timestamp,
            CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var time)) return;
        start ??= time;
        var seconds = (time - start.Value).TotalSeconds;
        if (seconds < 0 || seconds > workout.ElapsedSeconds || Points.Count > 0 && seconds <= Points[^1].Seconds)
            return;

        var extensions = point.Element(ns + "Extensions");
        XElement? Extension(string name) => extensions?.Descendants().FirstOrDefault(e => e.Name.LocalName == name);
        var distance = Number(point.Element(ns + "DistanceMeters"));
        var elevation = Number(point.Element(ns + "AltitudeMeters"), -12_000, 12_000);
        var bpm = metrics ? WorkoutTelemetry.ValidBpm(Number(point.Element(ns + "HeartRateBpm")?.Element(ns + "Value"))) : null;
        var cadence = Number(point.Element(ns + "Cadence") ?? Extension("RunCadence") ?? Extension("Cadence"), 0, 300);
        var speed = Number(point.Element(ns + "Speed") ?? Extension("Speed"), 0, 100);

        // Only differentiate adjacent readings. Don't bridge pauses, track boundaries or counter resets.
        if (speed == null && prior?.DistanceMeters is { } last && distance is { } current)
        {
            var interval = seconds - prior.Seconds;
            if (interval is > 0 and <= 60 && current > last)
            {
                var derived = (current - last) / interval;
                if (derived <= (workout.IsRun ? 15 : 50)) speed = derived;
            }
        }
        if (latitude == null && distance == null && elevation == null && bpm == null && cadence == null && speed == null)
            return;
        previous = new WorkoutSample(seconds, distance, elevation, bpm, speed, cadence, Latitude: latitude, Longitude: longitude);
        Points.Add(previous);
    }

    private static double? Number(XElement? field, double min = 0, double max = double.MaxValue) =>
        double.TryParse(field?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) &&
        value >= min && value <= max ? value : null;
}
