using System.Net;
using System.Text;
using System.Text.Json;
using System.Web;

namespace HealthDashboard.Tests;

public sealed class GoogleHealthClientTests
{
    private static readonly DateOnly Start = new(2026, 3, 7);
    private const string Root = "/v4/users/me/dataTypes/";

    [Fact]
    public async Task SyncDeadlineRetainsCompletedReadsAndDoesNotBlameTheLastRequest()
    {
        using var deadline = new CancellationTokenSource();
        using var caller = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var threeStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var count = 0;
        using var http = new HttpClient(new AsyncHandler(async (request, token) =>
        {
            var current = Interlocked.Increment(ref count);
            if (current == 3) threeStarted.SetResult();
            if (current == 4) deadline.Cancel();
            if (request.RequestUri!.AbsolutePath == Root + "steps/dataPoints:dailyRollUp")
            {
                await threeStarted.Task.WaitAsync(token);
                return Reply(HttpStatusCode.OK, Rollup("\"steps\":{\"countSum\":\"4372\"}"));
            }
            await Task.Delay(Timeout.Infinite, token);
            throw new InvalidOperationException();
        })) { BaseAddress = new Uri("https://health.googleapis.com/v4/") };
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token", new HashSet<string> { GoogleScopes.Activity },
            Start, Start, caller.Token, [new HealthDay(Start, Steps: 90, DistanceMeters: 1352)], deadline: deadline.Token);
        Assert.Equal(4, count);
        Assert.Equal(1, result.Completed);
        Assert.Equal(new HealthDay(Start, Steps: 4372, DistanceMeters: 1352), Assert.Single(result.Days));
        var issue = Assert.Single(result.Denied);
        Assert.Equal("sync", issue.Operation);
        Assert.Equal("SYNC_DEADLINE", issue.Reason);
        Assert.Null(issue.StatusCode);
    }

    [Fact]
    public async Task CancellingTheCallerNeverRetriesOrReportsASyncTimeout()
    {
        using var caller = new CancellationTokenSource();
        var calls = 0;
        using var http = new HttpClient(new AsyncHandler((_, token) =>
        {
            Interlocked.Increment(ref calls);
            caller.Cancel();
            return Task.FromCanceled<HttpResponseMessage>(token);
        })) { BaseAddress = new Uri("https://health.googleapis.com/v4/") };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new GoogleHealthClient(http).ReadAsync(
            "test-access-token", new HashSet<string> { GoogleScopes.Sleep }, Start, Start, caller.Token));
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task TransientPageTimeoutRetriesOnlyTheFailedPageBeforePublishing()
    {
        var attempts = 0;
        using var http = Fake((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath != Root + "steps/dataPoints:dailyRollUp") return "{}";
            attempts++;
            if (attempts == 1)
                return """
                    {"rollupDataPoints":[{"civilStartTime":{"date":{"year":2026,"month":3,"day":7}},"steps":{"countSum":"5"}}],
                     "nextPageToken":"next/read+"}
                    """;
            Assert.Equal("next/read+", body.GetProperty("pageToken").GetString());
            if (attempts == 2) throw new TaskCanceledException("slow page");
            return """
                {"rollupDataPoints":[{"civilStartTime":{"date":{"year":2026,"month":3,"day":8}},"steps":{"countSum":"8"}}]}
                """;
        });
        var days = await Read(http, GoogleScopes.Activity, Start, Start.AddDays(1));
        Assert.Equal(3, attempts);
        Assert.Equal([5d, 8d], days.Select(day => day.Steps!.Value));
    }

    private sealed class AsyncHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond)
        : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            respond(request, ct);
    }

    [Fact]
    public async Task ActivityUsesCivilDailyWindowsAndPreservesZerosAndGapsAcrossPages()
    {
        var calls = 0;
        using var http = Fake((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath is not (Root + "steps/dataPoints:dailyRollUp" or
                Root + "distance/dataPoints:dailyRollUp" or Root + "active-zone-minutes/dataPoints:dailyRollUp")) return "{}";
            Interlocked.Increment(ref calls);
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal(1, body.GetProperty("windowSizeDays").GetInt32());
            Assert.InRange(body.GetProperty("pageSize").GetInt32(), 1, 90);
            Assert.Equal(Start, Boundary(body, "start"));
            Assert.Equal(Start.AddDays(3), Boundary(body, "end"));
            if (body.TryGetProperty("pageToken", out var token))
            {
                Assert.Equal(Root + "steps/dataPoints:dailyRollUp", request.RequestUri!.PathAndQuery);
                Assert.Equal("p+2=", token.GetString());
                return """
                    {"rollupDataPoints":[
                      {"civilStartTime":{"date":{"year":2026,"month":3,"day":7}},"steps":{"countSum":"3210"}}
                    ]}
                    """;
            }
            return request.RequestUri!.PathAndQuery switch
            {
                Root + "steps/dataPoints:dailyRollUp" => """
                    {"rollupDataPoints":[
                      {"civilStartTime":{"date":{"year":2026,"month":3,"day":9}},"steps":{"countSum":"0"}},
                      {"civilStartTime":{"date":{"year":2026,"month":3,"day":8}}}
                    ],"nextPageToken":"p+2="}
                    """,
                Root + "distance/dataPoints:dailyRollUp" => """
                    {"rollupDataPoints":[
                      {"civilStartTime":{"date":{"year":2026,"month":3,"day":7}},"distance":{"millimetersSum":"2015250"}},
                      {"civilStartTime":{"date":{"year":2026,"month":3,"day":8}},"distance":{"millimetersSum":0}}
                    ]}
                    """,
                Root + "active-zone-minutes/dataPoints:dailyRollUp" => """
                    {"rollupDataPoints":[
                      {"civilStartTime":{"date":{"year":2026,"month":3,"day":7}},
                       "activeZoneMinutes":{"sumInFatBurnHeartZone":"10","sumInCardioHeartZone":"6","sumInPeakHeartZone":4}},
                      {"civilStartTime":{"date":{"year":2026,"month":3,"day":8}},"activeZoneMinutes":{"sumInPeakHeartZone":"2"}}
                    ]}
                    """,
                _ => throw new InvalidOperationException()
            };
        });

        var days = await Read(http, GoogleScopes.Activity, Start, Start.AddDays(2));

        Assert.Equal(4, calls);
        Assert.Null(http.DefaultRequestHeaders.Authorization);
        Assert.Equal([new HealthDay(Start, 3210, 2015.25, 20), new HealthDay(Start.AddDays(1), null, 0, 2),
            new HealthDay(Start.AddDays(2), 0)], days);
    }

    [Fact]
    public async Task SleepSumsReconciledMinutesOnceOnTheLocalWakeDayIncludingNaps()
    {
        var start = new DateOnly(2026, 12, 31);
        using var http = Fake((request, _) =>
        {
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Null(request.Content);
            Assert.Equal(Root + "sleep/dataPoints:reconcile", request.RequestUri!.AbsolutePath);
            var query = HttpUtility.ParseQueryString(request.RequestUri.Query);
            Assert.Equal("25", query["pageSize"]);
            Assert.Equal("sleep.interval.civil_end_time >= \"2026-12-31\" AND sleep.interval.civil_end_time < \"2027-01-02\"", query["filter"]);
            if (query["pageToken"] == null)
                return """
                    {"dataPoints":[
                      {"dataPointName":"night","sleep":{"interval":{"endTime":"2027-01-01T01:00:00Z",
                        "civilEndTime":{"date":{"year":2026,"month":12,"day":31}}},
                        "summary":{"minutesAsleep":"407","minutesInSleepPeriod":"460"}}},
                      {"sleep":{"interval":{"endTime":"2027-01-01T02:00:00Z","endUtcOffset":"-28800s"},
                        "summary":{"minutesInSleepPeriod":"100"}}}
                    ],"nextPageToken":"p+2&="}
                    """;
            Assert.Equal("p+2&=", query["pageToken"]);
            return """
                {"dataPoints":[
                  {"dataPointName":"night","sleep":{"interval":{"endTime":"2027-01-01T01:00:00Z","endUtcOffset":"-28800s"},
                    "summary":{"minutesAsleep":"407"}}},
                  {"sleep":{"interval":{"endTime":"2027-01-01T04:00:00Z","endUtcOffset":"-28800s"},"summary":{"minutesAsleep":15}}},
                  {"sleep":{"interval":{"endTime":"2026-12-31T22:00:00Z","endUtcOffset":"19800s"},"summary":{"minutesAsleep":"303"}}},
                  {"sleep":{"interval":{"endTime":"2027-01-02T08:00:00Z","endUtcOffset":"0s"},"summary":{"minutesAsleep":"66"}}}
                ]}
                """;
        });

        var days = await Read(http, GoogleScopes.Sleep, start, start.AddDays(1));

        Assert.Equal([start, start.AddDays(1)], days.Select(d => d.Date));
        Assert.Equal([422d, 303d], days.Select(d => d.SleepMinutes));
        Assert.Equal(407, days[0].MainSleepMinutes);
    }

    [Fact]
    public async Task MetricsUseDailyDateFiltersAndOnlyTheDailyHrvValue()
    {
        using var http = Fake((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath is not (Root + "daily-resting-heart-rate/dataPoints:reconcile" or
                Root + "daily-heart-rate-variability/dataPoints:reconcile")) return "{}";
            Assert.Equal(HttpMethod.Get, request.Method);
            var filter = HttpUtility.ParseQueryString(request.RequestUri!.Query)["filter"];
            if (request.RequestUri.AbsolutePath == Root + "daily-resting-heart-rate/dataPoints:reconcile")
            {
                Assert.Equal("daily_resting_heart_rate.date >= \"2026-03-07\" AND daily_resting_heart_rate.date < \"2026-03-09\"", filter);
                return """{"dataPoints":[{"dailyRestingHeartRate":{"date":{"year":2026,"month":3,"day":7},"beatsPerMinute":"62"}}]}""";
            }
            Assert.Equal(Root + "daily-heart-rate-variability/dataPoints:reconcile", request.RequestUri.AbsolutePath);
            Assert.Equal("daily_heart_rate_variability.date >= \"2026-03-07\" AND daily_heart_rate_variability.date < \"2026-03-09\"", filter);
            return """
                {"dataPoints":[
                  {"dailyHeartRateVariability":{"date":{"year":2026,"month":3,"day":8},"averageHeartRateVariabilityMilliseconds":42.75}},
                  {"dailyHeartRateVariability":{"date":{"year":2026,"month":3,"day":7},"nonRemHeartRateBeatsPerMinute":"55"}}
                ]}
                """;
        });

        var days = await Read(http, GoogleScopes.Metrics, Start, Start.AddDays(1));

        Assert.Equal([new HealthDay(Start, RestingBpm: 62), new HealthDay(Start.AddDays(1), HrvMs: 42.75)], days);
    }

    [Fact]
    public async Task SleepTemperatureRecoversOnlyAnUnambiguousSameRecordDeltaAndKeepsRealZero()
    {
        const string type = "daily-sleep-temperature-derivations";
        var requests = new List<string>();
        using var http = Fake((request, _) =>
        {
            var uri = request.RequestUri!;
            requests.Add(uri.AbsolutePath);
            if (uri.AbsolutePath == Root + type + "/dataPoints:reconcile")
                return """
                    {"dataPoints":[
                      {"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":7},"nightlyTemperatureCelsius":"NaN","baselineTemperatureCelsius":32}},
                      {"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":8},"nightlyTemperatureCelsius":33}},
                      {"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":9},"nightlyTemperatureCelsius":32,"baselineTemperatureCelsius":32}}
                    ]}
                    """;
            Assert.Equal(Root + type + "/dataPoints", uri.AbsolutePath);
            var query = HttpUtility.ParseQueryString(uri.Query);
            if (query["filter"]!.Contains("2026-03-07"))
            {
                if (query["pageToken"] == null)
                    return """
                        {"dataPoints":[{"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":7},
                          "nightlyTemperatureCelsius":"Infinity","baselineTemperatureCelsius":34}}],"nextPageToken":"more"}
                        """;
                return """
                    {"dataPoints":[{"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":7},
                      "nightlyTemperatureCelsius":"32.5","baselineTemperatureCelsius":33}}]}
                    """;
            }
            return """
                {"dataPoints":[
                  {"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":8},"nightlyTemperatureCelsius":33,"baselineTemperatureCelsius":32}},
                  {"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":8},"nightlyTemperatureCelsius":33,"baselineTemperatureCelsius":34}}
                ]}
                """;
        });
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token",
            new HashSet<string> { GoogleScopes.Metrics }, Start, Start.AddDays(2), default,
            [new HealthDay(Start) { SkinTemperatureUnavailable = true }], selected: new HashSet<string> { type });
        Assert.Empty(result.Denied);
        Assert.Equal(4, requests.Count);
        Assert.Equal(-.5, result.Days[0].SkinTemperatureDelta);
        Assert.False(result.Days[0].SkinTemperatureUnavailable);
        Assert.Null(result.Days[1].SkinTemperatureDelta);
        Assert.True(result.Days[1].SkinTemperatureUnavailable);
        Assert.Equal(0, result.Days[2].SkinTemperatureDelta);
        Assert.False(result.Days[2].SkinTemperatureUnavailable);
    }

    [Fact]
    public async Task LongRangesSplitAtNinetyDaysWithoutDroppingOrRepeatingTheBoundary()
    {
        var ranges = new List<(DateOnly, DateOnly)>();
        using var http = Fake((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath is not (Root + "steps/dataPoints:dailyRollUp" or
                Root + "distance/dataPoints:dailyRollUp" or Root + "active-zone-minutes/dataPoints:dailyRollUp")) return "{}";
            lock (ranges) ranges.Add((Boundary(body, "start"), Boundary(body, "end")));
            return "{}";
        });
        var days = await Read(http, GoogleScopes.Activity, Start, Start.AddDays(90));
        Assert.Equal(3, ranges.Count(r => r == (Start, Start.AddDays(90))));
        Assert.Equal(3, ranges.Count(r => r == (Start.AddDays(90), Start.AddDays(91))));
        Assert.Equal(91, days.Count);
        Assert.Equal(new HealthDay(Start.AddDays(90)), days[^1]);
    }

    [Fact]
    public async Task WriteOnlyGrantMakesNoRequests()
    {
        using var http = Fake((_, _) => throw new InvalidOperationException());
        var days = await Read(http, "https://www.googleapis.com/auth/googlehealth.sleep.writeonly", Start, Start);
        Assert.Equal(new HealthDay(Start), Assert.Single(days));
    }

    [Fact]
    public async Task ExtendedRollupsRespectShortWindowsAndKeepMetricUnitsDistinct()
    {
        var pairs = new Dictionary<string, List<(DateOnly Start, DateOnly End)>>();
        using var http = Fake((request, body) =>
        {
            var path = request.RequestUri!.AbsolutePath;
            Assert.DoesNotContain("nutrition", path);
            Assert.DoesNotContain("hydration", path);
            Assert.DoesNotContain("mindfulness", path);
            if (!path.EndsWith(":dailyRollUp", StringComparison.Ordinal))
            {
                return path switch
                {
                    Root + "daily-vo2-max/dataPoints:reconcile" =>
                        """{"dataPoints":[{"dailyVo2Max":{"date":{"year":2026,"month":3,"day":7},"vo2Max":41.6,"cardioFitnessLevel":"GOOD"}}]}""",
                    Root + "daily-sleep-temperature-derivations/dataPoints:reconcile" =>
                        """{"dataPoints":[{"dailySleepTemperatureDerivations":{"date":{"year":2026,"month":3,"day":7},"nightlyTemperatureCelsius":33.3,"baselineTemperatureCelsius":33.8}}]}""",
                    Root + "daily-respiratory-rate/dataPoints:reconcile" =>
                        """{"dataPoints":[{"dailyRespiratoryRate":{"date":{"year":2026,"month":3,"day":7},"breathsPerMinute":15.2}}]}""",
                    Root + "daily-oxygen-saturation/dataPoints:reconcile" =>
                        """{"dataPoints":[{"dailyOxygenSaturation":{"date":{"year":2026,"month":3,"day":7},"averagePercentage":97.5}}]}""",
                    _ => "{}"
                };
            }
            var type = path.Split('/')[5];
            if (type is "heart-rate" or "active-minutes" or "total-calories")
            {
                Assert.InRange(body.GetProperty("pageSize").GetInt32(), 1, 14);
                lock (pairs)
                {
                    if (!pairs.TryGetValue(type, out var calls)) pairs[type] = calls = [];
                    calls.Add((Boundary(body, "start"), Boundary(body, "end")));
                }
            }
            if (Boundary(body, "start") != Start) return "{}";
            string? value = type switch
            {
                "total-calories" => "\"totalCalories\":{\"kcalSum\":2026}",
                "active-energy-burned" => "\"activeEnergyBurned\":{\"kcalSum\":451}",
                "weight" => "\"weight\":{\"weightGramsAvg\":70600}",
                "active-minutes" => """
                   "activeMinutes":{"activeMinutesRollupByActivityLevel":[{"activityLevel":"MODERATE","activeMinutesSum":"20"},{"activityLevel":"VIGOROUS","activeMinutesSum":"15"},{"activityLevel":"LIGHT","activeMinutesSum":"70"}]}
                   """,
                "time-in-heart-rate-zone" => """
                   "timeInHeartRateZone":{"timeInHeartRateZones":[{"heartRateZone":"VIGOROUS","duration":"930s"}]}
                   """,
                "heart-rate" => "\"heartRate\":{\"beatsPerMinuteMin\":45,\"beatsPerMinuteMax\":143,\"beatsPerMinuteAvg\":72}",
                _ => null
            };
            return value == null ? "{}" : Rollup(value);
        });
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token",
            new HashSet<string> { GoogleScopes.Activity, GoogleScopes.Metrics }, Start, Start.AddDays(29), CancellationToken.None);
        Assert.Empty(result.Denied);
        Assert.Equal(3, pairs.Count);
        foreach (var ranges in pairs.Values)
            Assert.Equal([(Start, Start.AddDays(14)), (Start.AddDays(14), Start.AddDays(28)), (Start.AddDays(28), Start.AddDays(30))], ranges);
        var day = result.Days[0];
        Assert.Equal(2026, day.TotalCalories);
        Assert.Equal(451, day.ActiveCalories);
        Assert.Equal(35, day.ActiveMinutes);
        Assert.Equal(15.5, day.VigorousMinutes);
        Assert.Null(day.PeakMinutes);
        Assert.Equal(70.6, day.WeightKg);
        Assert.Equal(72, day.AverageBpm);
        Assert.Equal(97.5, day.OxygenPercent);
        Assert.Equal(15.2, day.RespiratoryRate);
        Assert.Equal(-.5, day.SkinTemperatureDelta);
        Assert.Equal(41.6, day.Vo2Max);
        Assert.Null(result.Days[1].TotalCalories);
    }

    [Fact]
    public async Task HourlyActivityHandlesTheMissingSpringHourAndZeroSteps()
    {
        using var http = Fake((request, body) =>
        {
            if (request.RequestUri!.AbsolutePath != Root + "steps/dataPoints:rollUp") return "{}";
            var range = body.GetProperty("range");
            Assert.Equal("3600s", body.GetProperty("windowSize").GetString());
            Assert.Equal(TimeSpan.FromHours(23), range.GetProperty("endTime").GetDateTimeOffset() -
                range.GetProperty("startTime").GetDateTimeOffset());
            return """
                {"rollupDataPoints":[
                  {"startTime":"2026-03-08T09:00:00Z","steps":{"countSum":"0"}},
                  {"startTime":"2026-03-08T10:00:00Z","steps":{"countSum":"300"}}
                ]}
                """;
        });
        var day = Start.AddDays(1);
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token",
            new HashSet<string> { GoogleScopes.Activity }, day, day, CancellationToken.None,
            zone: TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"));
        var hours = Assert.Single(result.Days).HourlySteps!;
        Assert.Equal(0, hours[1]);
        Assert.Null(hours[2]);
        Assert.Equal(300, hours[3]);
    }

    [Fact]
    public async Task OptionalReadsRequestOnlyGrantedCategoriesAndExcludeOverlappingPauses()
    {
        using var http = Fake((request, _) => request.RequestUri!.AbsolutePath switch
        {
            Root + "nutrition-log/dataPoints:dailyRollUp" => Rollup("""
                "nutritionLog":{"energy":{"kcalSum":1200},"totalFat":{"gramsSum":34},"nutrients":[{"nutrient":"PROTEIN","quantity":{"gramsSum":53}}]}
                """),
            Root + "nutrition-log/dataPoints:reconcile" => """
                {"dataPoints":[
                  {"nutritionLog":{"interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":7}}},"mealType":"LUNCH","energy":{"kcal":220}}},
                  {"nutritionLog":{"interval":{"civilStartTime":{"date":{"year":2026,"month":3,"day":7}}},"mealType":"LUNCH","energy":{"kcal":180}}}
                ]}
                """,
            Root + "hydration-log/dataPoints:dailyRollUp" => Rollup("\"hydrationLog\":{\"amountConsumed\":{\"millilitersSum\":1700}}"),
            "/v4beta/users/me/dataTypes/mindfulness-session/dataPoints:reconcile" => """
                {"dataPoints":[{"mindfulnessSession":{
                  "interval":{"startTime":"2026-03-07T13:00:00Z","endTime":"2026-03-07T13:20:00Z","civilStartTime":{"date":{"year":2026,"month":3,"day":7}}},
                  "pauseIntervals":[{"startTime":"2026-03-07T13:02:00Z","endTime":"2026-03-07T13:04:00Z"},
                    {"startTime":"2026-03-07T13:03:00Z","endTime":"2026-03-07T13:05:00Z"},
                    {"startTime":"2026-03-07T13:19:00Z"}]}}]}
                """,
            _ => throw new InvalidOperationException("Unexpected stream")
        });
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token",
            new HashSet<string> { GoogleScopes.Nutrition, GoogleScopes.Mindfulness }, Start, Start, CancellationToken.None);
        Assert.Empty(result.Denied);
        var day = Assert.Single(result.Days);
        Assert.Equal(1200, day.FoodCalories);
        Assert.Equal(400, day.MealCalories!["Lunch"]);
        Assert.Equal(53, day.ProteinGrams);
        Assert.Equal(34, day.FatGrams);
        Assert.Null(day.CarbsGrams);
        Assert.Equal(1700, day.WaterMl);
        Assert.Equal(16, day.MindfulMinutes);
    }

    [Fact]
    public async Task UnavailableBetaStreamDoesNotBlockReadOnlyEventDates()
    {
        using var http = FakeResponse((request, _) =>
        {
            var url = request.RequestUri!;
            if (url.AbsolutePath.StartsWith("/v4beta/"))
                return Reply(HttpStatusCode.Forbidden, """{"error":{"details":[{"reason":"API_PRIVATE_PREVIEW_ACCESS_DENIED"}]}}""");
            var fields = HttpUtility.ParseQueryString(url.Query)["fields"]!;
            Assert.DoesNotContain("waveform", fields);
            Assert.DoesNotContain("resultClassification", fields);
            Assert.DoesNotContain("alertWindows", fields);
            return url.AbsolutePath switch
            {
                Root + "electrocardiogram/dataPoints" => Reply(HttpStatusCode.OK, """
                    {"dataPoints":[{"electrocardiogram":{"interval":{"startTime":"2026-03-08T06:00:00Z"}}},
                                   {"electrocardiogram":{"interval":{"startTime":"2026-03-09T06:00:00Z"}}}]}
                    """),
                Root + "irregular-rhythm-notification/dataPoints" => Reply(HttpStatusCode.OK, """
                    {"dataPoints":[{"irregularRhythmNotification":{"interval":{"startTime":"2026-03-07T03:00:00Z",
                      "civilStartTime":{"date":{"year":2026,"month":3,"day":7}}}}}]}
                    """),
                _ => throw new InvalidOperationException("Unexpected stream")
            };
        });
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token",
            new HashSet<string> { GoogleScopes.Mindfulness, GoogleScopes.Ecg, GoogleScopes.Rhythm },
            Start, Start, CancellationToken.None, zone: TimeZoneInfo.FindSystemTimeZoneById("America/Los_Angeles"));
        var day = Assert.Single(result.Days);
        Assert.Equal(1, day.EcgCount);
        Assert.Equal(1, day.IrregularRhythmCount);
        Assert.Equal("mindfulness-session", Assert.Single(result.Denied).Operation);
    }

    private static string Rollup(string field) =>
        "{\"rollupDataPoints\":[{\"civilStartTime\":{\"date\":{\"year\":2026,\"month\":3,\"day\":7}}," + field + "}]}";

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MinuteEstimateUsesFreshHeartZonesAndDoesNotReplaceEarlierDataWhenThrottled(bool throttled)
    {
        var cached = new HealthDay(Start, Steps: 80) { EstimatedCardioLoad = 77 };
        using var http = FakeResponse((request, body) =>
        {
            var type = request.RequestUri!.AbsolutePath;
            var minute = body.ValueKind == JsonValueKind.Object && body.TryGetProperty("windowSize", out var size)
                && size.GetString() == "60s";
            if (minute && throttled && type == Root + "heart-rate/dataPoints:rollUp")
                return Reply(HttpStatusCode.TooManyRequests, "private error");
            return Reply(HttpStatusCode.OK, type switch
            {
                Root + "steps/dataPoints:dailyRollUp" => Rollup("\"steps\":{\"countSum\":\"880\"}"),
                Root + "daily-resting-heart-rate/dataPoints:reconcile" => """
                    {"dataPoints":[{"dailyRestingHeartRate":{"date":{"year":2026,"month":3,"day":7},"beatsPerMinute":"60"}}]}
                    """,
                Root + "daily-heart-rate-zones/dataPoints:reconcile" => """
                    {"dataPoints":[{"dailyHeartRateZones":{"date":{"year":2026,"month":3,"day":7},
                    "heartRateZones":[{"heartRateZoneType":"PEAK","minBeatsPerMinute":"145","maxBeatsPerMinute":"160"}]}}]}
                    """,
                Root + "steps/dataPoints:rollUp" when minute => """
                    {"rollupDataPoints":[{"startTime":"2026-03-07T01:00:00Z","steps":{"countSum":"66"}}]}
                    """,
                Root + "heart-rate/dataPoints:rollUp" when minute => """
                    {"rollupDataPoints":[{"startTime":"2026-03-07T01:00:00Z","heartRate":{"beatsPerMinuteAvg":110}}]}
                    """,
                _ => "{}"
            });
        });
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token",
            new HashSet<string> { GoogleScopes.Activity, GoogleScopes.Metrics }, Start, Start, CancellationToken.None, [cached]);
        var day = Assert.Single(result.Days);
        Assert.Equal(880, day.Steps);
        Assert.Equal(60, day.RestingBpm);
        if (throttled)
        {
            Assert.Equal("RATE_LIMIT_EXCEEDED", Assert.Single(result.Denied).Reason);
            Assert.Equal(77, day.EstimatedCardioLoad);
        }
        else
        {
            Assert.Empty(result.Denied);
            Assert.Equal(.7851, day.EstimatedCardioLoad!.Value, 4);
            Assert.Equal(1, day.LoadObservedMinutes);
        }
    }

    [Fact]
    public async Task FailureRetainsStatusButNotThePayload()
    {
        using var http = Fake((_, _) => "private error", HttpStatusCode.TooManyRequests);
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => Read(http, GoogleScopes.Sleep, Start, Start));
        Assert.Equal(HttpStatusCode.TooManyRequests, error.StatusCode);
        Assert.DoesNotContain("private error", error.Message);
    }

    [Fact]
    public async Task DeniedSecondPageKeepsCachedStepsButSuccessfulEmptyDistanceClearsStaleData()
    {
        using var http = FakeResponse((request, body) =>
        {
            if (body.ValueKind == JsonValueKind.Object && body.TryGetProperty("pageToken", out _))
                return Reply(HttpStatusCode.Forbidden, """{"error":{"details":[{"reason":"DATA_ACCESS_DENIED"}]}}""");
            return Reply(HttpStatusCode.OK, request.RequestUri!.AbsolutePath == Root + "steps/dataPoints:dailyRollUp"
                ? """
                  {"rollupDataPoints":[{"civilStartTime":{"date":{"year":2026,"month":3,"day":7}},"steps":{"countSum":"20"}}],
                   "nextPageToken":"another-page"}
                  """
                : "{}");
        });
        var result = await new GoogleHealthClient(http).ReadAsync("test-access-token", new HashSet<string> { GoogleScopes.Activity },
            Start, Start, CancellationToken.None, [new HealthDay(Start, Steps: 1000, DistanceMeters: 345)]);
        Assert.Equal("steps", Assert.Single(result.Denied).Operation);
        Assert.Equal(new HealthDay(Start, Steps: 1000), Assert.Single(result.Days));
    }

    [Theory]
    [InlineData("""{"error":{"errors":[{"reason":"accessNotConfigured"}]}}""", "SERVICE_DISABLED")]
    [InlineData("""{"error":{"details":[{"reason":"private-value"}]}}""", "PERMISSION_DENIED")]
    [InlineData("private-value", "PERMISSION_DENIED")]
    public async Task OnlyKnownGoogleReasonsCanAppearInDiagnostics(string payload, string expected)
    {
        using var response = Reply(HttpStatusCode.Forbidden, payload);
        var denial = await Assert.ThrowsAsync<GoogleHealthAccessException>(() =>
            GoogleHealthAccessException.EnsureSuccessAsync(response, "sleep", CancellationToken.None));
        Assert.Equal(expected, denial.Reason);
        Assert.DoesNotContain("private-value", denial.Message);
    }

    [Fact]
    public async Task RepeatedPageTokenStopsTheRead()
    {
        var calls = 0;
        using var http = Fake((_, _) => { calls++; return """{"nextPageToken":"again"}"""; });
        await Assert.ThrowsAsync<InvalidDataException>(() => Read(http, GoogleScopes.Sleep, Start, Start));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("""{"unexpected":[]}""")]
    [InlineData("""{"rollupDataPoints":[{"civilStartTime":{"date":{"year":2026,"month":3,"day":7}},"steps":{"countSum":"unknown"}}]}""")]
    public async Task MalformedResponsesAreNotReportedAsEmptyOrZero(string json)
    {
        using var http = Fake((_, _) => json);
        await Assert.ThrowsAsync<JsonException>(() => Read(http, GoogleScopes.Activity, Start, Start));
    }

    [Theory]
    [InlineData("""{"dataPoints":[{"sleep":{"interval":{"endTime":"2026-03-07T02:00:00Z"},"summary":{"minutesAsleep":"240"}}}]}""")]
    [InlineData("""{"dataPoints":[{"sleep":{"interval":{"endTime":"2026-03-07T02:00:00Z","endUtcOffset":"0s"},"summary":{"minutesAsleep":"-1"}}}]}""")]
    public async Task InvalidSessionsCannotInventAMeasurementOrAssumeTheServerTimeZone(string json)
    {
        using var http = Fake((_, _) => json);
        await Assert.ThrowsAsync<InvalidDataException>(() => Read(http, GoogleScopes.Sleep, Start, Start));
    }

    private static async Task<IReadOnlyList<HealthDay>> Read(HttpClient http, string scope, DateOnly from, DateOnly through) =>
        (await new GoogleHealthClient(http).ReadAsync("test-access-token", new HashSet<string> { scope }, from, through, CancellationToken.None)).Days;

    private static DateOnly Boundary(JsonElement body, string key)
    {
        var date = body.GetProperty("range").GetProperty(key).GetProperty("date");
        return new DateOnly(date.GetProperty("year").GetInt32(), date.GetProperty("month").GetInt32(), date.GetProperty("day").GetInt32());
    }

    private static HttpClient Fake(Func<HttpRequestMessage, JsonElement, string> respond, HttpStatusCode status = HttpStatusCode.OK)
        => FakeResponse((request, body) => Reply(status, respond(request, body)));

    private static HttpResponseMessage Reply(HttpStatusCode status, string json)
        => new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static HttpClient FakeResponse(Func<HttpRequestMessage, JsonElement, HttpResponseMessage> respond)
        => new(new Handler(respond)) { BaseAddress = new Uri("https://health.googleapis.com/v4/") };

    private sealed class Handler(Func<HttpRequestMessage, JsonElement, HttpResponseMessage> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal("Bearer test-access-token", request.Headers.Authorization?.ToString());
            Assert.DoesNotContain("test-access-token", request.RequestUri!.AbsoluteUri);
            using var body = request.Content == null ? null : JsonDocument.Parse(await request.Content.ReadAsStringAsync(ct));
            return respond(request, body?.RootElement ?? default);
        }
    }
}
