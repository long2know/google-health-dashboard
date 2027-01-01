using System.Text;

namespace HealthDashboard.Tests;

public sealed class StravaImportTests
{
    private const string Header = "Activity ID,Activity Date,Activity Name,Activity Type";

    [Fact]
    public void ReadsActivityJsonWithoutRoundingIdsOrInferringOtherMetrics()
    {
        var rows = Read("\uFEFF \n" + """
            [{"stravaId":"9007199254740993","title":"Indoor hills","type":"Ride","start":"2026-02-01T06:17:30.123+05:30",
              "trainer":true,"distance":5112.5,"duration":900,"elevation":92.5,"description":"private",
              "calories":345,"elapsedTime":1000,"streams":[{"location":"private"}]},
             {"stravaId":"2","title":"Weights","type":"Workout","start":"2026-02-02T00:00:00Z",
              "trainer":false,"distance":null,"duration":1200,"elevation":null}]
            """);
        Assert.Equal(2, rows.Count);
        var start = new DateTimeOffset(2026, 2, 1, 6, 17, 30, 123, TimeSpan.FromHours(5.5));
        Assert.Equal(new StravaActivity("9007199254740993", "Indoor hills", "Ride", start, 5112.5, 900,
            ElevationGainMeters: 92.5, Trainer: true), rows[0]);
        Assert.Equal(start.Offset, rows[0].Start.Offset);
        Assert.Equal(new StravaActivity("2", "Weights", "Workout", new(2026, 2, 2, 0, 0, 0, TimeSpan.Zero),
            MovingSeconds: 1200), rows[1]);
    }

    [Fact]
    public void ReadsQuotedEnglishExportInUtcUsingRawDataNotDisplayColumns()
    {
        var item = Assert.Single(Read("\uFEFF" + Header +
            ",Activity Description,Elapsed Time,Distance,Max Heart Rate,Relative Effort,Elapsed Time,Moving Time," +
            "Distance,Elevation Gain,Max Heart Rate,Average Heart Rate,Calories,Trainer,Relative Effort\r\n" +
            "9007199254740993,\"Aug 9, 2026, 8:09:07\u202FPM\",\"Indoor, \"\"hills\"\"\",Ride,\"private, notes\r\n" +
            "more notes\",650,\"6,85\",170,14,650.5,601.5,11020.25,23.5,172,143.5,415.5,TRUE,14\r\n"));
        Assert.Equal(new StravaActivity("9007199254740993", "Indoor, \"hills\"", "Ride",
            new(2026, 8, 9, 20, 9, 7, TimeSpan.Zero), 11020.25, 601.5, 650.5, 23.5, 143.5, 172, 415.5, true), item);
        Assert.Equal(TimeSpan.Zero, item.Start.Offset);
    }

    [Fact]
    public void ReadsNumericTrainerFlagsAndTreatsUnrecordedHeartRateAsMissing()
    {
        var activity = Assert.Single(Read(Header + ",Trainer,Average Heart Rate,Max Heart Rate\n" +
            "2,\"Aug 12, 2026, 12:00:00 AM\",Indoor ride,Ride,1,0,0"));
        Assert.True(activity.Trainer);
        Assert.Null(activity.AverageBpm);
        Assert.Null(activity.MaxBpm);
    }

    [Fact]
    public void LeavesAmbiguousDistanceAndMissingMeasurementsUnset()
    {
        var rows = Read(Header + ",Distance,Elapsed Time,Calories\n" +
            "1,\"11 Aug 2026, 05:06:07\",Morning run,Run,5.3,1234,\n" +
            "2,\"Aug 12, 2026, 12:00:00 AM\",Yoga,Yoga,,,120");
        Assert.Equal(2, rows.Count);
        Assert.Equal(new StravaActivity("1", "Morning run", "Run", new(2026, 8, 11, 5, 6, 7, TimeSpan.Zero),
            ElapsedSeconds: 1234), rows[0]);
        Assert.Equal(new StravaActivity("2", "Yoga", "Yoga", new(2026, 8, 12, 0, 0, 0, TimeSpan.Zero),
            Calories: 120), rows[1]);
    }

    [Theory]
    [InlineData("""{"private":[]}""")]
    [InlineData("""[{"private":}]""")]
    [InlineData("""[{"stravaId":123,"title":"private","type":"Run","start":"2026-01-10T00:00:00Z"}]""")]
    [InlineData("""[{"stravaId":"1","title":"private","type":"Run","start":"2026-01-10T00:00:00"}]""")]
    [InlineData("""[{"stravaId":"1","stravaId":"2","title":"private","type":"Run","start":"2026-01-10T00:00:00Z"}]""")]
    [InlineData(Header + ",Moving Time\n1,\"Jan 10, 2026, 7:00:00 AM\",private,Run,NaN")]
    [InlineData(Header + "\n1,\"01/10/2026 07:00:00\",private,Run")]
    [InlineData(Header + "\n1,\"Jan 10, 2026, 7:00:00 AM\",\"private\"junk,Run")]
    [InlineData(Header + "\n1,\"Jan 10, 2026, 7:00:00 AM\",\"private,Run")]
    [InlineData(Header + "\n1,\"Jan 10, 2026, 7:00:00 AM\",private")]
    [InlineData(Header + ",Activity ID\n1,\"Jan 10, 2026, 7:00:00 AM\",private,Run,2")]
    public void RejectsMalformedOrUnsupportedFilesWithoutEchoingInput(string file)
    {
        var error = Assert.Throws<InvalidDataException>(() => Read(file));
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public void RejectsExcessivelyWideRowsAndInvalidUtf8EvenInUnusedFields()
    {
        var padding = new string(',', 10_000);
        const string row = "\n1,\"Jan 10, 2026, 7:00:00 AM\",Morning run,Run";
        Assert.Throws<InvalidDataException>(() => Read(Header + padding + row + padding));
        var bytes = Encoding.UTF8.GetBytes(Header + ",Activity Description" + row + ",x");
        bytes[^1] = 0xff;
        Assert.Throws<InvalidDataException>(() => StravaImport.Read(bytes));
    }

    private static IReadOnlyList<StravaActivity> Read(string text) => StravaImport.Read(Encoding.UTF8.GetBytes(text));
}
