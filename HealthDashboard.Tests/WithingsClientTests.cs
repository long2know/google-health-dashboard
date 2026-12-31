using System.Net;
using Microsoft.AspNetCore.WebUtilities;

namespace HealthDashboard.Tests;

public sealed class WithingsClientTests
{
    private const string ClientId = "test-client", Secret = "test-only-secret";
    private static readonly DateTimeOffset Now = DateTimeOffset.FromUnixTimeSeconds(1700000000);
    private static readonly WithingsGrant Grant = new("test-access", "test-refresh", Now.AddHours(3), "123");

    [Fact]
    public async Task RequestsOnlyMetricsAndExchangesAndRotatesTokensInFormBodies()
    {
        const string callback = "https://example.org/health/callback?return=%2F&a=b";
        const string state = "nonce+/=&?";
        var calls = 0;
        using var http = Fake((path, form) =>
        {
            Assert.Equal("/v2/oauth2", path);
            Assert.Equal("requesttoken", form["action"]);
            Assert.Equal(ClientId, form["client_id"]);
            Assert.Equal(Secret, form["client_secret"]);
            if (++calls == 1)
            {
                Assert.Equal(6, form.Count);
                Assert.Equal("authorization_code", form["grant_type"]);
                Assert.Equal("code+&=", form["code"]);
                Assert.Equal(callback, form["redirect_uri"]);
                return Json("""
                    {"status":0,"body":{"userid":123,"access_token":"test-access","refresh_token":"test-refresh",
                      "expires_in":10800,"scope":"user.metrics","token_type":"Bearer"}}
                    """);
            }
            Assert.Equal(5, form.Count);
            Assert.Equal("refresh_token", form["grant_type"]);
            Assert.Equal(Grant.RefreshToken, form["refresh_token"]);
            return Json("""
                {"status":0,"body":{"userid":"123","access_token":"replacement","refresh_token":"rotated","expires_in":900}}
                """);
        });
        var client = Client(http);
        var url = new Uri(client.AuthorizationUrl(callback, state));
        Assert.Equal("https://account.withings.com/oauth2_user/authorize2", url.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(url.Query);
        Assert.Equal(5, query.Count);
        Assert.Equal("code", query["response_type"].ToString());
        Assert.Equal(ClientId, query["client_id"].ToString());
        Assert.Equal("user.metrics", query["scope"].ToString());
        Assert.Equal(callback, query["redirect_uri"].ToString());
        Assert.Equal(state, query["state"].ToString());
        var issued = await client.ExchangeAsync("code+&=", callback, default);
        Assert.Equal(Grant, issued);
        Assert.DoesNotContain(issued.AccessToken, issued.ToString());
        Assert.DoesNotContain(issued.RefreshToken, issued.ToString());
        Assert.Equal(new WithingsGrant("replacement", "rotated", Now.AddMinutes(15), Grant.UserId),
            await client.RefreshAsync(issued, default));
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("""{"status":401,"error":"private"}""", HttpStatusCode.OK, "REFRESH_TOKEN_INVALID", true)]
    [InlineData("""{"error":"invalid_grant","error_description":"private"}""", HttpStatusCode.BadRequest, "REFRESH_TOKEN_INVALID", true)]
    [InlineData("""{"error":"invalid_client"}""", HttpStatusCode.Unauthorized, "INVALID_CLIENT", false)]
    [InlineData("""{"status":0,"body":{"userid":124,"access_token":"private","refresh_token":"a","expires_in":50}}""",
        HttpStatusCode.OK, "USER_MISMATCH", true)]
    [InlineData("""{"status":0,"body":{"userid":123,"access_token":"private","refresh_token":"a","expires_in":50,"scope":"user.info"}}""",
        HttpStatusCode.OK, "MISSING_SCOPE", true)]
    [InlineData("""{"status":0,"body":{"userid":123,"access_token":"private","expires_in":50}}""",
        HttpStatusCode.OK, "INVALID_RESPONSE", false)]
    public async Task RefusesInvalidRefreshGrantsWithoutDisclosingProviderResponses(string json, HttpStatusCode status,
        string reason, bool reconnect)
    {
        using var http = Fake((_, _) => Json(json, status));
        var error = await Assert.ThrowsAsync<WithingsException>(() => Client(http).RefreshAsync(Grant, default));
        Assert.Equal((reason, reconnect), (error.Reason, error.ReconnectRequired));
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public async Task ARejectedAuthorizationCodeRequiresNewConsentNotAnAccessTokenRefresh()
    {
        using var http = Fake((_, _) => Json("""{"status":304,"error":"private"}"""));
        var error = await Assert.ThrowsAsync<WithingsException>(() =>
            Client(http).ExchangeAsync("private", "https://example.org/health/callback", default));
        Assert.Equal("AUTHORIZATION_CODE_INVALID", error.Reason);
        Assert.True(error.ReconnectRequired);
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public async Task RevokesEvenAfterAccessExpiresUsingSignedNonceAndUserIdWithoutSendingTokens()
    {
        var calls = 0;
        using var http = Fake((path, form) =>
        {
            Assert.Equal(ClientId, form["client_id"]);
            if (++calls == 1)
            {
                Assert.Equal("/v2/signature", path);
                Assert.Equal(4, form.Count);
                Assert.Equal("getnonce", form["action"]);
                Assert.Equal("1700000000", form["timestamp"]);
                Assert.Equal("28afedfadc7dae6f8de215b89048357f5fe1c456da7f53487ca9e3020d7b3009", form["signature"]);
                return Json("""{"status":0,"body":{"nonce":"test-once"}}""");
            }
            Assert.Equal("/v2/oauth2", path);
            Assert.Equal(5, form.Count);
            Assert.Equal("revoke", form["action"]);
            Assert.Equal("test-once", form["nonce"]);
            Assert.Equal(Grant.UserId, form["userid"]);
            Assert.Equal("38cf92302330bc12a360e6b2f7b1efaacaf91fbbae1ba1568595986bfb758f74", form["signature"]);
            return Json("""{"status":0,"body":{}}""");
        });
        await Client(http).RevokeAsync(Grant with { ExpiresAt = Now }, default);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task FollowsProviderOffsetsAndUsesNewestCompleteGroupsWithinTheAbsoluteInterval()
    {
        var calls = 0;
        using var http = Fake((path, form) =>
        {
            Assert.Equal("/measure", path);
            Assert.Equal("getmeas", form["action"]);
            Assert.Equal("1", form["category"]);
            var requested = form["meastypes"].Split(',');
            Assert.All(new[] { "1", "9", "10", "11", "77", "88" }, value => Assert.Contains(value, requested));
            Assert.Equal("1700000000", form["startdate"]);
            Assert.Equal("1700000059", form["enddate"]);
            if (++calls == 1)
            {
                Assert.Equal(5, form.Count);
                return Json("""
                    {"status":0,"body":{"timezone":"Asia/Tokyo","more":1,"offset":47,"measuregrps":[
                      {"grpid":9007199254740993,"date":1700000000,"modified":21,"category":1,"measures":[
                        {"type":9,"value":815,"unit":-1},{"type":11,"value":70,"unit":0},{"type":10,"value":12,"unit":1}]},
                      {"grpid":20,"date":1700000059,"modified":10,"measures":[{"type":77,"value":40,"unit":0}]},
                      {"grpid":21,"date":1699999999,"measures":[{"type":77,"value":45,"unit":0}]},
                      {"grpid":22,"date":1700000060,"measures":[{"type":77,"value":42,"unit":0}]}]}}
                    """);
            }
            Assert.Equal(6, form.Count);
            Assert.Equal("47", form["offset"]);
            return Json("""
                {"status":0,"body":{"more":0,"measuregrps":[
                  {"grpid":"9007199254740993","date":1700000000,"modified":20,"measures":[{"type":9,"value":99,"unit":0}]},
                  {"grpid":20,"date":1700000059,"modified":22,"measures":[
                    {"type":1,"value":71250,"unit":-3},{"type":88,"value":3250,"unit":-3},{"type":77,"value":4325,"unit":-2}]},
                  {"grpid":23,"date":1700000059,"category":2,"measures":[{"type":77,"value":41,"unit":0}]}]}}
                """);
        });
        var readings = await Client(http).ReadAsync(Grant, Now.ToOffset(TimeSpan.FromHours(-8)),
            Now.AddMinutes(1).ToOffset(TimeSpan.FromHours(3)), default);
        Assert.Equal(2, calls);
        Assert.Empty(http.DefaultRequestHeaders);
        Assert.Equal(2, readings.Count);
        Assert.Equal(70, readings[0].Details!.Values["withingsPulse"]);
        Assert.Equal(new WithingsMeasurement("9007199254740993", Now, 120, 81.5, null, null), readings[0] with { Details = null });
        Assert.Equal(new WithingsMeasurement("20", Now.AddSeconds(59), null, null, 3.25, 43.25, 71.25), readings[1]);
    }

    [Fact]
    public async Task KeepsSparseGroupsSeparateAtTheSameInstantAndIgnoresMissingOrInvalidData()
    {
        using var http = Fake((_, _) => Json("""
            {"status":0,"body":{"measuregrps":[
              {"grpid":1,"date":1700000000,"measures":[{"type":10,"value":130,"unit":0}]},
              {"grpid":2,"date":1700000001,"measures":[{"type":10,"value":125,"unit":0},{"type":9,"value":null,"unit":0}]},
              {"grpid":3,"date":1700000001,"measures":[{"type":9,"value":80,"unit":0},{"type":88,"value":300},{"type":77,"value":0,"unit":0}]},
              {"grpid":4,"date":1700000001,"measures":[{"type":77,"value":40,"unit":400},{"type":999,"value":20,"unit":0}]},
              {"grpid":5,"date":1700000001,"measures":null},
              {"grpid":6,"date":1700000001,"measures":[{"type":1,"value":"705","unit":"-1"}]},
              {"grpid":7,"date":1700000001,"measures":[{"type":1,"value":-70000,"unit":-3},{"type":1,"value":70}]},
              {"date":1700000001,"measures":[{"type":88,"value":3,"unit":0}]}]}}
            """));
        var at = Now.AddSeconds(1);
        var readings = await Client(http).ReadAsync(Grant, Now.AddTicks(1), at.AddTicks(1), default);
        Assert.Equal([new WithingsMeasurement("2", at, 125, null, null, null),
            new WithingsMeasurement("3", at, null, 80, null, null),
            new WithingsMeasurement("6", at, null, null, null, null, 70.5)], readings);
    }

    [Fact]
    public async Task SeparatesSegmentMeasurementsAndKeepsOnlyReportedPublicBiomarkers()
    {
        using var http = Fake((_, form) =>
        {
            var requested = form["meastypes"].Split(',');
            Assert.All(new[] { "4", "5", "6", "8", "76", "91", "155", "158", "159", "167", "168", "169", "170", "173", "174",
                "175", "196", "226", "227", "229" }, value => Assert.Contains(value, requested));
            Assert.DoesNotContain(requested, value => value is "271" or "272" or "273");
            return Json("""
                {"status":0,"body":{"measuregrps":[
                  {"grpid":5,"date":1700000000,"attrib":0,"model":"Body Scan","deviceid":"private","measures":[
                    {"type":1,"value":80000,"unit":-3},{"type":4,"value":175,"unit":-2},
                    {"type":5,"value":60,"unit":0},{"type":6,"value":250,"unit":-1},
                    {"type":8,"value":2000,"unit":-2},{"type":76,"value":56,"unit":0},
                    {"type":168,"value":16,"unit":0},{"type":169,"value":24,"unit":0},
                    {"type":170,"value":55,"unit":-1},{"type":226,"value":1620,"unit":0},
                    {"type":227,"value":42,"unit":0},{"type":91,"value":727,"unit":-2},
                    {"type":155,"value":45,"unit":0},{"type":167,"value":85,"unit":0},
                    {"type":158,"value":84,"unit":0},{"type":159,"value":81,"unit":0},
                    {"type":196,"value":0,"unit":0},{"type":229,"value":731,"unit":-1},
                    {"type":173,"position":3,"value":4100,"unit":-3},{"type":174,"position":"3","value":9,"unit":-1},
                    {"type":175,"position":3,"value":35,"unit":-1},{"type":175,"position":2,"value":37,"unit":-1},
                    {"type":175,"value":3,"unit":0},{"type":272,"value":80,"unit":0}]},
                  {"grpid":6,"date":1700000000,"measures":[{"type":196,"value":101,"unit":0},
                    {"type":167,"value":-1,"unit":0},{"type":6,"value":200,"unit":0},{"type":273,"value":49,"unit":0}]}]}}
                """);
        });
        var group = Assert.Single(await Client(http).ReadAsync(Grant, Now, Now.AddMinutes(1), default));
        Assert.Equal(80, group.WeightKg);
        var details = Assert.IsType<WithingsDetails>(group.Details);
        Assert.Equal("Body Scan", details.Model);
        Assert.Equal(0, details.Attribution);
        var expected = new Dictionary<string, double> {
            ["heightCm"] = 175, ["bodyFatPercent"] = 25, ["fatFreeMassKg"] = 60, ["fatMassKg"] = 20,
            ["muscleMassKg"] = 56, ["extracellularWaterKg"] = 16, ["intracellularWaterKg"] = 24, ["visceralFatIndex"] = 5.5,
            ["basalMetabolicRate"] = 1620, ["metabolicAge"] = 42, ["pulseWaveVelocity"] = 7.27, ["vascularAge"] = 45,
            ["leftFootNerveHealth"] = 84, ["rightFootNerveHealth"] = 81,
            ["nerveHealthScore"] = 85, ["nerveResponseScore"] = 0, ["skinConductance"] = 73.1
        };
        Assert.Equal(expected.Count, details.Values.Count);
        foreach (var (key, value) in expected) Assert.Equal(value, details.Values[key], 4);
        Assert.Equal([3, 3, 3, 2, null], details.Segments.Select(s => s.Position));
        Assert.Equal(["fatFreeMassKg", "fatMassKg", "muscleMassKg", "muscleMassKg", "muscleMassKg"],
            details.Segments.Select(s => s.Metric));
        Assert.Equal([4.1, .9, 3.5, 3.7, 3], details.Segments.Select(s => Math.Round(s.Kg, 2)));
    }

    [Fact]
    public async Task ARejectedDeviceSpecificFilterFallsBackForTheRestOfTheImport()
    {
        var calls = 0;
        using var http = Fake((_, form) =>
        {
            var types = form["meastypes"].Split(',');
            if (++calls == 1)
            {
                Assert.Contains("158", types);
                return Json("""{"status":293,"error":"invalid filter"}""", HttpStatusCode.BadRequest);
            }
            Assert.DoesNotContain("158", types);
            Assert.DoesNotContain("159", types);
            Assert.Contains("196", types);
            return Json("""
                {"status":0,"body":{"measuregrps":[{"grpid":5,"date":1700000000,
                  "measures":[{"type":1,"value":80,"unit":0}]}]}}
                """);
        });
        var client = Client(http);
        Assert.Equal(80, Assert.Single(await client.ReadAsync(Grant, Now, Now.AddMinutes(1), default)).WeightKg);
        Assert.Empty(await client.ReadAsync(Grant, Now.AddDays(-2), Now, default));
        Assert.Equal(3, calls);
    }

    [Theory]
    [InlineData("""{"status":401,"error":"private"}""", HttpStatusCode.OK, "ACCESS_TOKEN_EXPIRED")]
    [InlineData("private", HttpStatusCode.Unauthorized, "ACCESS_TOKEN_EXPIRED")]
    [InlineData("""{"error":"invalid_token"}""", HttpStatusCode.Forbidden, "ACCESS_TOKEN_EXPIRED")]
    [InlineData("""{"status":601}""", HttpStatusCode.OK, "RATE_LIMIT_EXCEEDED")]
    [InlineData("""{"status":0,"body":{"measuregrps":[]}}""", HttpStatusCode.BadGateway, "HTTP_ERROR")]
    [InlineData("""{"status":999,"error":"private"}""", HttpStatusCode.OK, "API_ERROR")]
    [InlineData("""{"status":0,"body":{}}""", HttpStatusCode.OK, "INVALID_RESPONSE")]
    [InlineData("""{"status":401,"status":0,"body":{"measuregrps":[]}}""", HttpStatusCode.OK, "INVALID_RESPONSE")]
    [InlineData("""{"status":0,"body":{"more":1,"offset":47,"measuregrps":[]}}""", HttpStatusCode.OK, "INVALID_RESPONSE")]
    public async Task RejectsFailedOrStalledSecondPageInsteadOfReturningPartialData(string json, HttpStatusCode status,
        string reason)
    {
        var calls = 0;
        using var http = Fake((_, _) => ++calls == 1 ? Json("""
            {"status":0,"body":{"more":1,"offset":47,"measuregrps":[
              {"grpid":3,"date":1700000001,"measures":[{"type":88,"value":3,"unit":0}]}]}}
            """) : Json(json, status));
        var error = await Assert.ThrowsAsync<WithingsException>(() =>
            Client(http).ReadAsync(Grant, Now, Now.AddMinutes(1), default));
        Assert.Equal(2, calls);
        Assert.Equal(reason, error.Reason);
        Assert.False(error.ReconnectRequired);
        Assert.DoesNotContain("private", error.ToString());
    }

    [Fact]
    public async Task RejectsExpiredAccessLocallyPreservesCancellationAndSanitizesTransportErrors()
    {
        var calls = 0;
        using var http = Fake((_, _) =>
        {
            calls++;
            throw new HttpRequestException(Secret);
        });
        var client = Client(http);
        var error = await Assert.ThrowsAsync<WithingsException>(() =>
            client.ReadAsync(Grant with { ExpiresAt = Now }, Now, Now.AddSeconds(1), default));
        Assert.Equal("ACCESS_TOKEN_EXPIRED", error.Reason);
        Assert.False(error.ReconnectRequired);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            client.ReadAsync(Grant, Now, Now.AddSeconds(1), new CancellationToken(true)));
        Assert.Empty(await client.ReadAsync(Grant, Now, Now, default));
        Assert.Equal(0, calls);
        var network = await Assert.ThrowsAsync<WithingsException>(() => client.RefreshAsync(Grant, default));
        Assert.Equal("NETWORK_ERROR", network.Reason);
        Assert.DoesNotContain(Secret, network.ToString());
    }

    private static WithingsClient Client(HttpClient http) => new(http, ClientId, Secret, new Clock());
    private sealed class Clock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpResponseMessage Json(string json, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(json), ReasonPhrase = "private" };

    private static HttpClient Fake(Func<string, Dictionary<string, string>, HttpResponseMessage> send) =>
        new(new Handler(send)) { BaseAddress = new("https://wbsapi.withings.net/") };

    private sealed class Handler(Func<string, Dictionary<string, string>, HttpResponseMessage> send) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            var path = request.RequestUri!.AbsolutePath;
            Assert.Equal("https://wbsapi.withings.net" + path, request.RequestUri.AbsoluteUri);
            Assert.Equal("application/x-www-form-urlencoded", request.Content!.Headers.ContentType!.MediaType);
            if (path == "/measure") Assert.Equal("Bearer " + Grant.AccessToken, request.Headers.Authorization?.ToString());
            else Assert.Null(request.Headers.Authorization);
            var form = QueryHelpers.ParseQuery(await request.Content.ReadAsStringAsync(ct));
            return send(path, form.ToDictionary(pair => pair.Key, pair => pair.Value.ToString()));
        }
    }
}
