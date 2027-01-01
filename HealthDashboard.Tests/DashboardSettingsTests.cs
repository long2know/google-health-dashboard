using System.Security.Cryptography;
using System.Net;
using Microsoft.Extensions.Configuration;

namespace HealthDashboard.Tests;

public sealed class DashboardSettingsTests
{
    [Fact]
    public void RenamedMountReusesTheExistingEncryptedDatabaseAndLegacyServerCredentials()
    {
        var directory = Directory.CreateTempSubdirectory("dashboard-upgrade-");
        try
        {
            var previous = Path.Combine(directory.FullName, "google-health-dashboard.sqlite");
            var current = Path.Combine(directory.FullName, "health-dashboard.sqlite");
            using var config = new ConfigurationManager
            {
                ["GoogleHealthDashboard:SqlitePath"] = previous,
                ["GoogleHealthDashboard:EncryptionKey"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),
                ["GoogleHealthDashboard:Google:ClientId"] = "existing-id",
                ["GoogleHealthDashboard:Google:ClientSecret"] = "test-only",
                ["GoogleHealthDashboard:Google:AllowedEmails"] = "example@example.test",
                ["GoogleHealthDashboard:SyncMinutes"] = "30"
            };
            var store = new AccountStore(new DashboardSettings(config));
            var grant = new GoogleGrant("access", "keep-refresh", DateTimeOffset.UtcNow, [GoogleScopes.Activity]);
            store.Save("owner", new HealthAccount(grant, "example@example.test", "UTC", [new(new(2026, 1, 1), Steps: 18)]));
            config["HealthDashboard:SqlitePath"] = current;
            var settings = new DashboardSettings(config);
            Assert.True(settings.Configured);
            Assert.Equal(30, settings.SyncMinutes);
            Assert.Equal("https://apps.long2know.com/health-dashboard/oauth/google/callback", settings.RedirectUri);
            Assert.Equal("https://apps.long2know.com/health-dashboard/oauth/withings/callback", settings.WithingsRedirectUri);
            var account = new AccountStore(settings).Read("owner")!;
            Assert.Equal("keep-refresh", account.Grant.RefreshToken);
            Assert.Equal(18, Assert.Single(account.Days).Steps);
            Assert.False(File.Exists(current));
        }
        finally { directory.Delete(true); }
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("31")]
    [InlineData("1.5")]
    public void RejectsInvalidSyncLookbacks(string value)
    {
        using var config = new ConfigurationManager { ["HealthDashboard:SyncLookbackDays"] = value };
        Assert.Throws<InvalidOperationException>(() => new DashboardSettings(config));
    }

    [Theory]
    [InlineData("90", "90")]
    [InlineData("30", "60")]
    [InlineData("5", "4")]
    public void TimeoutsMustLeaveRoomForIndependentRequests(string sync, string request)
    {
        using var config = new ConfigurationManager
        {
            ["HealthDashboard:SyncTimeoutSeconds"] = sync,
            ["HealthDashboard:Google:TimeoutSeconds"] = request
        };
        Assert.Throws<InvalidOperationException>(() => new DashboardSettings(config));
    }

    [Fact]
    public void EndurainRequiresPublicHttpsUnlessTheOperatorPinsASpecificSite()
    {
        using var config = new ConfigurationManager();
        var settings = new DashboardSettings(config);
        Assert.True(EndurainTransport.Allowed("https://fitness.example.org", settings));
        Assert.False(EndurainTransport.Allowed("https://localhost", settings));
        Assert.False(EndurainTransport.Allowed("https://example.org:8443", settings));
        foreach (var address in new[] { "127.0.0.1", "::ffff:10.1.2.3", "192.168.1.2", "169.254.169.254", "fe80::1", "::1", "fd00::1" })
            Assert.False(EndurainTransport.IsPublic(IPAddress.Parse(address)));
        Assert.True(EndurainTransport.IsPublic(IPAddress.Parse("8.8.8.8")));
        Assert.True(EndurainTransport.IsPublic(IPAddress.Parse("2606:4700:4700::1111")));
        config["HealthDashboard:Endurain:TrustedBaseUrl"] = "https://fitness.local:8443/app/";
        settings = new DashboardSettings(config);
        Assert.True(EndurainTransport.Allowed("https://fitness.local:8443/app", settings));
        Assert.False(EndurainTransport.Allowed("https://fitness.local:8443/other", settings));
        Assert.False(EndurainTransport.Allowed("https://fitness.example.org", settings));
    }

    [Fact]
    public void HexAndBase64OpenTheSameEncryptedAccount()
    {
        var directory = Directory.CreateTempSubdirectory("dashboard-keys-");
        try
        {
            var key = RandomNumberGenerator.GetBytes(32);
            using var config = new ConfigurationManager
            {
                ["HealthDashboard:SqlitePath"] = Path.Combine(directory.FullName, "health.sqlite"),
                ["HealthDashboard:EncryptionKey"] = Convert.ToBase64String(key)
            };
            var store = new AccountStore(new DashboardSettings(config));
            var grant = new GoogleGrant("access", "refresh", DateTimeOffset.UtcNow, [GoogleScopes.Sleep]);
            store.Save("owner", new HealthAccount(grant, "test@example.org", "UTC", []));

            foreach (var hex in new[] { Convert.ToHexStringLower(key), Convert.ToHexString(key) })
            {
                config["HealthDashboard:EncryptionKey"] = hex;
                var reopened = new AccountStore(new DashboardSettings(config));
                Assert.Equal(grant.RefreshToken, reopened.Read("owner")!.Grant.RefreshToken);
            }
        }
        finally { directory.Delete(true); }
    }

    [Fact]
    public void RejectsMalformedOrWrongLengthKeysWithoutPrintingThem()
    {
        string[] invalidKeys =
        [
            new string('a', 62), new string('f', 66), new string('g', 64),
            Convert.ToBase64String(new byte[31]), Convert.ToBase64String(new byte[33])
        ];
        foreach (var invalid in invalidKeys)
        {
            using var config = new ConfigurationManager { ["HealthDashboard:EncryptionKey"] = invalid };
            var error = Assert.Throws<InvalidOperationException>(() => new DashboardSettings(config));
            Assert.Contains("EncryptionKey", error.Message);
            Assert.DoesNotContain(invalid, error.Message);
        }
    }
}
