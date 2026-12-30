using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;

namespace GoogleHealthDashboard.Tests;

public sealed class SignInTests : IAsyncLifetime
{
    private const string Origin = "https://apps.long2know.com";
    private const string Base = Origin + "/google-health-dashboard/";
    private const string Callback = Base + "oauth/google/callback";
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dashboard-tests-");
    private readonly FakeGoogle google = new();
    private readonly CookieContainer cookies = new();
    private WebApplication app = null!;
    private HttpClient browser = null!;
    private string Database => Path.Combine(directory.FullName, "health.sqlite");

    public async Task InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        var config = builder.Configuration.GetSection("GoogleHealthDashboard");
        config["Google:ClientId"] = "test-client";
        config["Google:ClientSecret"] = "test-only";
        config["Google:AllowedEmails"] = "Alice@example.test, bob@example.test";
        config["EncryptionKey"] = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        config["SyncMinutes"] = "0";
        config["SqlitePath"] = Database;
        builder.Services.AddSingleton<IHttpClientFactory>(google);
        builder.Services.PostConfigure<OpenIdConnectOptions>(GoogleSignIn.Scheme, google.Configure);
        app = Program.Build(builder, new DashboardSettings(builder.Configuration));
        await app.StartAsync();
        browser = app.GetTestClient();
        browser.BaseAddress = new Uri(Base);
    }

    [Fact]
    public async Task AuthenticatesWithReadOnlyConsentAndKeepsAccountsAndTokensPrivate()
    {
        Assert.Equal("?connection=connected", await SignIn("alice"));
        var response = await Send("api/sync", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var alice = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(alice.GetProperty("signedIn").GetBoolean());
        Assert.Equal("alice@example.test", alice.GetProperty("userName").GetString());
        Assert.Equal("sleep", Assert.Single(alice.GetProperty("grants").EnumerateArray()).GetString());
        Assert.Contains(alice.GetProperty("days").EnumerateArray(), d => d.GetProperty("sleepMinutes").ToString() == "412");
        Assert.DoesNotContain("private-refresh", alice.ToString());
        var disk = Encoding.Latin1.GetString(await File.ReadAllBytesAsync(Database));
        Assert.DoesNotContain("private-refresh", disk);
        Assert.DoesNotContain("alice@example.test", disk);
        Assert.DoesNotContain("SleepMinutes", disk);

        google.Unavailable = true;
        var stale = await (await Send("api/sync", HttpMethod.Post)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(alice.GetProperty("days").ToString(), stale.GetProperty("days").ToString());
        Assert.NotEmpty(stale.GetProperty("syncError").GetString()!);
        Assert.Equal(HttpStatusCode.OK, (await Send("api/logout", HttpMethod.Post)).StatusCode);
        var anonymous = await (await Send("api/dashboard")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(anonymous.GetProperty("signedIn").GetBoolean());
        Assert.Empty(anonymous.GetProperty("days").EnumerateArray());

        Assert.Equal("?connection=connected", await SignIn("bob"));
        var bob = await (await Send("api/dashboard")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(bob.GetProperty("days").EnumerateArray());
        Assert.Equal(HttpStatusCode.OK, (await Send("api/google/disconnect", HttpMethod.Post)).StatusCode);
        Assert.True(google.Revoked);
        Assert.Single(app.Services.GetRequiredService<AccountStore>().Owners());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/sync", HttpMethod.Post)).StatusCode);
    }

    [Theory]
    [InlineData("outsider", true)]
    [InlineData("alice", false)]
    public async Task RequiresAllowedVerifiedEmail(string account, bool verified)
    {
        google.Verified = verified;
        Assert.Equal("?connection=forbidden", await SignIn(account));
        Assert.Empty(app.Services.GetRequiredService<AccountStore>().Owners());
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/sync", HttpMethod.Post)).StatusCode);
    }

    [Fact]
    public async Task WildcardAdmitsOtherVerifiedUsersButBlankAccessDisablesSignIn()
    {
        var settings = app.Services.GetRequiredService<DashboardSettings>();
        settings.AllowedEmails.Clear();
        var challenge = await Send("api/google/connect", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, challenge.StatusCode);
        settings.AllowedEmails.Add("*");
        Assert.Equal("?connection=connected", await SignIn("anyone"));
        var dashboard = await (await Send("api/dashboard")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("anyone@example.test", dashboard.GetProperty("userName").GetString());
        settings.AllowedEmails.Remove("*");
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send("api/sync", HttpMethod.Post)).StatusCode);
    }

    [Fact]
    public async Task RotatedRefreshTokenSurvivesRestartAndRevokedAccessStopsBackgroundSync()
    {
        google.ShortLived = true;
        Assert.Equal("?connection=connected", await SignIn("alice"));
        var accountStore = app.Services.GetRequiredService<AccountStore>();
        var owner = Assert.Single(accountStore.Owners());
        var first = await (await Send("api/sync", HttpMethod.Post)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(first.GetProperty("reconnectRequired").GetBoolean());
        Assert.Equal(1, google.RefreshCount);
        var reopened = new AccountStore(app.Services.GetRequiredService<DashboardSettings>());
        var saved = reopened.Read(owner)!;
        Assert.Equal("rotated", saved.Grant.RefreshToken);
        reopened.Save(owner, saved with { Grant = saved.Grant with { ExpiresAt = DateTimeOffset.UnixEpoch } });
        var denied = await (await Send("api/sync", HttpMethod.Post)).Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(denied.GetProperty("reconnectRequired").GetBoolean());
        Assert.Equal(first.GetProperty("days").ToString(), denied.GetProperty("days").ToString());
        await Send("api/sync", HttpMethod.Post);
        Assert.Equal(2, google.RefreshCount);
    }

    [Fact]
    public async Task RejectsUnsolicitedCallbacksAndCrossOriginRequests()
    {
        var callback = await Send("oauth/google/callback?code=sample&state=not-issued");
        Assert.Equal("/google-health-dashboard/?connection=failed", callback.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send("api/google/connect", HttpMethod.Post, "https://other.example")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send("/api/dashboard")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Send("/google-health-dashboard-other/api/dashboard")).StatusCode);
        Assert.Empty(app.Services.GetRequiredService<AccountStore>().Owners());
    }

    private async Task<string> SignIn(string account)
    {
        var challenge = await Send("api/google/connect", HttpMethod.Post);
        Assert.Equal(HttpStatusCode.Redirect, challenge.StatusCode);
        var values = QueryHelpers.ParseQuery(challenge.Headers.Location!.Query);
        Assert.Equal(Callback, values["redirect_uri"].ToString());
        Assert.Equal("offline", values["access_type"].ToString());
        Assert.Equal("S256", values["code_challenge_method"].ToString());
        var scopes = values["scope"].ToString().Split(' ');
        Assert.Equal(5, scopes.Length);
        Assert.All(GoogleScopes.Names.Keys, scope => Assert.Contains(scope, scopes));
        google.Nonce = values["nonce"].ToString();
        google.Account = account;
        var callback = await Send(QueryHelpers.AddQueryString("oauth/google/callback?code=example", "state", values["state"].ToString()));
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        return new Uri(browser.BaseAddress!, callback.Headers.Location!).Query;
    }

    private async Task<HttpResponseMessage> Send(string path, HttpMethod? method = null, string origin = Origin)
    {
        var uri = new Uri(browser.BaseAddress!, path);
        using var request = new HttpRequestMessage(method ?? HttpMethod.Get, uri);
        if (cookies.GetCookieHeader(uri) is { Length: > 0 } cookie)
            request.Headers.Add("Cookie", cookie);
        if (method == HttpMethod.Post)
        {
            request.Headers.Add("Origin", origin);
            if (path == "api/google/connect")
                request.Content = new FormUrlEncodedContent([new("timeZone", "UTC")]);
            else
                request.Headers.Add("X-Dashboard-Request", "1");
        }
        var response = await browser.SendAsync(request);
        if (response.Headers.TryGetValues("Set-Cookie", out var values))
            foreach (var value in values)
                cookies.SetCookies(uri, value);
        return response;
    }

    public async Task DisposeAsync()
    {
        browser.Dispose();
        await app.DisposeAsync();
        google.Dispose();
        directory.Delete(true);
    }

    private sealed class FakeGoogle : HttpMessageHandler, IHttpClientFactory
    {
        private const string Issuer = "https://accounts.google.com";
        private readonly RSA rsa = RSA.Create(2048);
        internal string Nonce { get; set; } = "";
        internal string Account { get; set; } = "";
        internal bool Verified { get; set; } = true;
        internal bool Revoked { get; private set; }
        internal bool Unavailable { get; set; }
        internal bool ShortLived { get; set; }
        internal int RefreshCount { get; private set; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false)
        {
            BaseAddress = new Uri(name == "health" ? "https://health.googleapis.com/v4/" : "https://oauth2.googleapis.com/")
        };

        internal void Configure(OpenIdConnectOptions options)
        {
            options.Configuration = new OpenIdConnectConfiguration
            {
                Issuer = Issuer,
                AuthorizationEndpoint = Issuer + "/o/oauth2/v2/auth",
                TokenEndpoint = "https://oauth2.googleapis.com/token",
                SigningKeys = { new RsaSecurityKey(rsa) }
            };
            options.Backchannel = CreateClient("oauth");
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.RequestUri!.AbsolutePath == "/revoke")
            {
                Revoked = true;
                return new HttpResponseMessage(HttpStatusCode.OK);
            }
            if (request.RequestUri.AbsolutePath == "/token")
            {
                var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
                if (form["grant_type"] == "refresh_token")
                {
                    RefreshCount++;
                    if (form["refresh_token"] == "rotated")
                        return new HttpResponseMessage(HttpStatusCode.BadRequest)
                        {
                            Content = JsonContent.Create(new { error = "invalid_grant" })
                        };
                    Assert.Equal("private-refresh", form["refresh_token"].ToString());
                    return Json(new { access_token = "renewed", refresh_token = "rotated", expires_in = 3600 });
                }
                Assert.Equal(Callback, form["redirect_uri"].ToString());
                Assert.NotEmpty(form["code_verifier"].ToString());
                var jwt = new JwtSecurityToken(Issuer, "test-client",
                    [new Claim("sub", Account), new Claim("email", Account + "@example.test"),
                     new Claim("email_verified", Verified.ToString(), ClaimValueTypes.Boolean),
                     new Claim("nonce", Nonce), new Claim("iat", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(), ClaimValueTypes.Integer64)],
                    expires: DateTime.UtcNow.AddMinutes(5),
                    signingCredentials: new SigningCredentials(new RsaSecurityKey(rsa), SecurityAlgorithms.RsaSha256));
                return Json(new
                {
                    id_token = new JwtSecurityTokenHandler().WriteToken(jwt),
                    token_type = "Bearer",
                    access_token = "example-access",
                    refresh_token = "private-refresh",
                    expires_in = ShortLived ? 5 : 3600,
                    scope = "openid email " + GoogleScopes.Sleep
                });
            }
            Assert.EndsWith("/sleep/dataPoints:reconcile", request.RequestUri.AbsolutePath);
            if (Unavailable)
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable);
            var date = DateTime.UtcNow.AddDays(-1);
            var interval = new { civilEndTime = new { date = new { date.Year, date.Month, date.Day } } };
            return Json(new { dataPoints = new[] { new { sleep = new { interval, summary = new { minutesAsleep = 412 } } } } });
        }

        private static HttpResponseMessage Json<T>(T value) =>
            new(HttpStatusCode.OK) { Content = JsonContent.Create(value) };

        protected override void Dispose(bool disposing)
        {
            if (disposing) rsa.Dispose();
            base.Dispose(disposing);
        }
    }
}
