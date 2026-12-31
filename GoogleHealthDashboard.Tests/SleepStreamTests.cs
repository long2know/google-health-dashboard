using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace GoogleHealthDashboard.Tests;

public sealed class SleepStreamTests
{
    private static readonly DateOnly Date = new(2026, 3, 8);

    [Fact]
    public async Task UsesDesignatedMainSessionAcrossPagesAndKeepsNapsOutOfItsStages()
    {
        using var http = Client(request =>
        {
            var query = HttpUtility.ParseQueryString(request.RequestUri!.Query);
            var fields = query["fields"];
            Assert.Contains("stagesSummary(type,minutes)", fields);
            Assert.Contains("stages(type,startTime,endTime)", fields);
            Assert.DoesNotContain("externalId", fields);
            Assert.Contains("shortAwakenings(startTime,endTime)", fields);
            if (query["pageToken"] == null)
                return """
                    {"dataPoints":[
                      {"dataPointName":"private-nap","sleep":{"metadata":{"nap":true,"externalId":"private-id"},
                        "interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":8},"time":{"hours":15}},
                          "civilEndTime":{"date":{"year":2026,"month":3,"day":8},"time":{"hours":15,"minutes":25}}},
                        "summary":{"minutesAsleep":"20"}}},
                      {"sleep":{"type":"STAGES","interval":{"endTime":"2026-03-08T14:00:00Z","endUtcOffset":"-25200s"},
                        "summary":{"minutesAsleep":150,"stagesSummary":[{"type":"LIGHT","minutes":120}]}}}
                    ],"nextPageToken":"next+page"}
                    """;
            Assert.Equal("next+page", query["pageToken"]);
            return """
                {"dataPoints":[
                  {"dataPointName":"private-nap","sleep":{"interval":{},"summary":{"minutesAsleep":"20"}}},
                  {"dataPointName":"private-main","sleep":{"type":"STAGES","metadata":{"mainSleep":true},
                    "interval":{"startTime":"2026-03-08T09:00:00Z","startUtcOffset":"-28800s",
                      "endTime":"2026-03-08T11:00:00Z","endUtcOffset":"-25200s"},
                    "summary":{"minutesAsleep":"105","minutesAwake":"15","minutesToFallAsleep":"0",
                      "stagesSummary":[{"type":"LIGHT","minutes":"40"},{"type":"DEEP","minutes":39},{"type":"REM","minutes":26}]},
                    "shortAwakenings":[{"startTime":"2026-03-08T09:10:00Z","endTime":"2026-03-08T09:11:00Z"},
                      {"startTime":"2026-03-08T09:10:30Z","endTime":"2026-03-08T09:11:30Z"}],
                    "stages":[{"type":"LIGHT","startTime":"2026-03-08T09:00:00Z","endTime":"2026-03-08T09:40:00Z"},
                      {"type":"DEEP","startTime":"2026-03-08T09:40:00Z","endTime":"2026-03-08T10:20:00Z"},
                      {"type":"REM","startTime":"2026-03-08T10:20:00Z","endTime":"2026-03-08T10:45:00Z"},
                      {"type":"AWAKE","startTime":"2026-03-08T10:45:00Z","endTime":"2026-03-08T11:00:00Z"}]}}
                ]}
                """;
        });
        HealthDay[] days = [new(Date, Steps: 42)];
        days = days.Select(await new GoogleHealthClient(http).ReadSleepAsync("sample", Date, Date.AddDays(1), CancellationToken.None)).ToArray();

        var day = days[0];
        Assert.Equal(42, day.Steps);
        Assert.Equal(275, day.SleepMinutes);
        Assert.Equal(105, day.MainSleepMinutes);
        Assert.Equal(120, day.TimeInBedMinutes);
        Assert.Equal(87.5, day.SleepEfficiency);
        Assert.Equal(0, day.TimeToSleepMinutes);
        Assert.Equal(15, day.AwakeMinutes);
        Assert.Equal(40, day.LightMinutes);
        Assert.Equal(39, day.DeepMinutes);
        Assert.Equal(26, day.RemMinutes);
        Assert.Equal(new DateTime(2026, 3, 8, 1, 0, 0), day.SleepSession!.Bedtime);
        Assert.Equal(new DateTime(2026, 3, 8, 4, 0, 0), day.SleepSession.WakeTime);
        Assert.Equal(new SleepBand("DEEP", 40, 80), day.SleepSession.Stages![1]);
        Assert.Equal(new SleepBand("SHORT_AWAKE", 10, 11.5), Assert.Single(day.SleepSession.ShortAwakenings!));
        Assert.Null(day.SleepSession.RestlessMinutes);
        Assert.Collection(day.OtherSleeps!, other => Assert.False(other.Nap), nap =>
        {
            Assert.True(nap.Nap);
            Assert.Equal(20, nap.Minutes);
            Assert.Equal(new DateTime(2026, 3, 8, 15, 25, 0), nap.WakeTime);
        });
        Assert.DoesNotContain("private-", JsonSerializer.Serialize(day));
    }

    [Fact]
    public async Task ClassicSleepUsesObservedStagesWithoutInventingRemLightDeepOrLatency()
    {
        using var http = Client(_ => """
            {"dataPoints":[{"sleep":{"type":"CLASSIC",
              "interval":{"startTime":"2026-03-08T22:30:00Z","endTime":"2026-03-09T01:00:00Z",
                "startUtcOffset":"-18000s","endUtcOffset":"-18000s"},
              "summary":{"minutesAsleep":"140","minutesInSleepPeriod":"150"},
              "stages":[{"type":"RESTLESS","startTime":"2026-03-08T22:30:00Z","endTime":"2026-03-08T22:32:30Z"},
                {"type":"ASLEEP","startTime":"2026-03-08T22:32:30Z","endTime":"2026-03-09T00:52:30Z"},
                {"type":"AWAKE","startTime":"2026-03-09T00:52:30Z","endTime":"2026-03-09T01:00:00Z"}]}}]}
            """);
        HealthDay[] days = [new(Date), new(Date.AddDays(1), Steps: 10, SleepMinutes: 99) { MainSleepMinutes = 99, DeepMinutes = 20 }];
        days = days.Select(await new GoogleHealthClient(http).ReadSleepAsync("sample", Date, Date.AddDays(2), CancellationToken.None)).ToArray();

        Assert.Equal(140, days[0].MainSleepMinutes);
        Assert.True(days[0].SleepSession!.Classic);
        Assert.Equal(2.5, days[0].SleepSession!.RestlessMinutes);
        Assert.Equal(7.5, days[0].AwakeMinutes);
        Assert.Null(days[0].RemMinutes);
        Assert.Null(days[0].LightMinutes);
        Assert.Null(days[0].DeepMinutes);
        Assert.Null(days[0].TimeToSleepMinutes);
        Assert.Equal(new HealthDay(Date.AddDays(1), Steps: 10), days[1]);
    }

    [Fact]
    public async Task WithoutAMainFlagPrefersStagedSleepAndKeepsMissingDataDistinctFromZero()
    {
        using var http = Client(_ => """
            {"dataPoints":[
              {"sleep":{"interval":{"civilEndTime":{"date":{"year":2026,"month":3,"day":8}}},
                "summary":{"minutesAsleep":"420"}}},
              {"sleep":{"type":"STAGES","interval":{"civilEndTime":{"date":{"year":2026,"month":3,"day":8}}},
                "summary":{"minutesAsleep":"360","stagesSummary":[{"type":"DEEP","minutes":"0"}]}}},
              {"sleep":{"metadata":{"processed":false},"interval":{"civilEndTime":{"date":{"year":2026,"month":3,"day":9}}}}}
            ]}
            """);
        HealthDay[] days = [new(Date), new(Date.AddDays(1))];
        days = days.Select(await new GoogleHealthClient(http).ReadSleepAsync("sample", Date, Date.AddDays(2), CancellationToken.None)).ToArray();

        Assert.Equal(780, days[0].SleepMinutes);
        Assert.Equal(360, days[0].MainSleepMinutes);
        Assert.Equal(0, days[0].DeepMinutes);
        Assert.Null(days[0].AwakeMinutes);
        Assert.Null(days[0].SleepEfficiency);
        Assert.Null(days[0].SleepSession!.Stages);
        Assert.True(days[1].SleepSession!.Processing);
        Assert.Null(days[1].SleepMinutes);
    }

    private static HttpClient Client(Func<HttpRequestMessage, string> reply) =>
        new(new Handler(reply)) { BaseAddress = new Uri("https://health.googleapis.com/v4/") };

    private sealed class Handler(Func<HttpRequestMessage, string> reply) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(reply(request), Encoding.UTF8, "application/json")
            });
    }
}
