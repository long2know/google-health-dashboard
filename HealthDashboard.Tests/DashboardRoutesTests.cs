using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;

namespace HealthDashboard.Tests;

public sealed class DashboardRoutesTests : IDisposable
{
    private readonly DirectoryInfo directory = Directory.CreateTempSubdirectory("dashboard-routes-");

    [Theory]
    [InlineData("")]
    [InlineData("/health-dashboard")]
    [InlineData("/sites/dashboard")]
    public async Task DeepLinksServeTheRootShellWithMountScopedAssets(string mount)
    {
        await using var app = Build(mount);
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Host = "apps.example.test";
        client.DefaultRequestHeaders.Add("X-Forwarded-Proto", "https");

        var shell = await client.GetStringAsync(mount + "/");
        Assert.Contains($"data-base-path=\"{mount}\"", shell);
        Assert.Contains($"href=\"{mount}/app.css\"", shell);
        Assert.Contains($"src=\"{mount}/app.js\"", shell);
        Assert.Equal("body {}", await client.GetStringAsync(mount + "/app.css"));
        Assert.Equal("export {}", await client.GetStringAsync(mount + "/app.js"));

        foreach (var route in new[] { "/today", "/fitness", "/fitness/workouts", "/sleep", "/health", "/profile" })
        {
            using var page = await client.GetAsync(mount + route);
            Assert.Equal(HttpStatusCode.OK, page.StatusCode);
            Assert.Equal("text/html", page.Content.Headers.ContentType?.MediaType);
            Assert.Equal(shell, await page.Content.ReadAsStringAsync());
            Assert.Equal(shell, await client.GetStringAsync(mount + route + "/?range=week"));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("/health-dashboard")]
    [InlineData("/sites/dashboard")]
    public async Task AnonymousLinkPreviewsUseThePublicMountWithoutSharingQueryDetails(string mount)
    {
        await using var app = Build(mount);
        await app.StartAsync();
        using var client = app.GetTestClient();
        client.DefaultRequestHeaders.Host = "internal:3000";
        var link = mount + "/fitness/workouts?workout=123456&date=2026-12-29";
        using var probe = await client.SendAsync(new HttpRequestMessage(HttpMethod.Head, link));
        Assert.Equal(HttpStatusCode.OK, probe.StatusCode);
        Assert.Equal("text/html", probe.Content.Headers.ContentType?.MediaType);

        var shell = await client.GetStringAsync(link);
        var site = $"https://apps.example.test{mount}/";
        Assert.Contains($"rel=\"icon\" href=\"{mount}/favicon.png\"", shell);
        Assert.Contains($"rel=\"apple-touch-icon\" href=\"{mount}/apple-touch-icon.png\"", shell);
        Assert.Contains($"property=\"og:url\" content=\"{site}\"", shell);
        Assert.Contains($"property=\"og:image\" content=\"{site}share.png\"", shell);
        Assert.Contains($"name=\"twitter:image\" content=\"{site}share.png\"", shell);
        Assert.DoesNotContain("internal:3000", shell);
        Assert.Equal(await client.GetStringAsync(mount + "/"), shell);
    }

    [Theory]
    [InlineData("")]
    [InlineData("/health-dashboard")]
    public async Task DeepLinksDoNotCaptureUnknownPathsOrServerEndpoints(string mount)
    {
        await using var app = Build(mount);
        await app.StartAsync();
        using var client = app.GetTestClient();

        foreach (var path in new[] { "/workouts", "/fitness/other", "/fitness/workouts/42", "/profile/other", "/missing.js",
            "/fitness/app.css", "/api/missing", "/oauth/missing" })
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(mount + path)).StatusCode);

        if (mount.Length > 0)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(mount + "-other/fitness")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/fitness/workouts")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/profile")).StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/app.js")).StatusCode);
        }
        using var version = await client.GetAsync(mount + "/api/version");
        Assert.Equal(HttpStatusCode.OK, version.StatusCode);
        Assert.Equal("application/json", version.Content.Headers.ContentType?.MediaType);
        using var callback = await client.GetAsync(mount + "/oauth/withings/callback");
        Assert.Equal(HttpStatusCode.Redirect, callback.StatusCode);
        Assert.Equal(mount + "/?connection=withings-failed", callback.Headers.Location?.OriginalString);
    }

    private WebApplication Build(string mount)
    {
        var web = directory.CreateSubdirectory("wwwroot");
        File.WriteAllText(Path.Combine(web.FullName, "app.css"), "body {}");
        File.WriteAllText(Path.Combine(web.FullName, "app.js"), "export {}");
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = directory.FullName });
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration["HealthDashboard:BaseUrl"] = $"https://apps.example.test{mount}/";
        builder.Configuration["HealthDashboard:SqlitePath"] = Path.Combine(directory.FullName, "health.sqlite");
        builder.Configuration["HealthDashboard:SyncMinutes"] = "0";
        return Program.Build(builder, new DashboardSettings(builder.Configuration));
    }

    public void Dispose() => directory.Delete(true);
}
