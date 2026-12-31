using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Xml;
using System.Xml.Linq;

namespace GoogleHealthDashboard;

internal sealed record WorkoutRoute(double[][][] Segments)
{
    private const int MaxBytes = 32 * 1024 * 1024;

    internal static async Task<WorkoutRoute> ReadAsync(HttpClient http, string accessToken, string id, CancellationToken ct)
    {
        if (!WorkoutSummary.IsId(id)) throw new ArgumentException("Invalid exercise ID.", nameof(id));
        using var request = new HttpRequestMessage(HttpMethod.Get,
            $"users/me/dataTypes/exercise/dataPoints/{id}:exportExerciseTcx?alt=media");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound) return new([]);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(MaxBytes, ct);
        using var stream = await response.Content.ReadAsStreamAsync(ct);
        return Parse(stream, ct);
    }

    private static WorkoutRoute Parse(Stream stream, CancellationToken ct)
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
        var count = 0;
        while (reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if (reader.NamespaceURI != ns.NamespaceName) continue;
            if (reader.LocalName == "Track")
            {
                segment = null;
                trackDepth = reader.IsStartElement() && !reader.IsEmptyElement ? reader.Depth : -1;
            }
            if (trackDepth < 0 || reader.Depth != trackDepth + 1 || reader.NodeType != XmlNodeType.Element ||
                reader.LocalName != "Trackpoint") continue;

            using var point = reader.ReadSubtree();
            var position = XElement.Load(point).Element(ns + "Position");
            if (!Coordinate(position, "LatitudeDegrees", 90, out var lat) ||
                !Coordinate(position, "LongitudeDegrees", 180, out var lon))
            {
                segment = null;
                continue;
            }
            segment ??= [];
            if (segment.Count != 0 && segment[^1][0] == lat && segment[^1][1] == lon) continue;
            segment.Add([lat, lon]);
            if (segment.Count == 2) tracks.Add(segment);
            if (++count > 150_000 || tracks.Count > 512) throw new InvalidDataException("Too many route samples.");
        }

        // Bound the map payload while retaining both endpoints of each track and gaps between tracks.
        var stride = Math.Max(1, (count + 4095) / 4096);
        return new(tracks.Select(track => track.Where((_, i) => i % stride == 0 || i == track.Count - 1).ToArray()).ToArray());

        bool Coordinate(XElement? position, string name, double limit, out double value) =>
            double.TryParse(position?.Element(ns + name)?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value)
            && Math.Abs(value) <= limit;
    }
}
