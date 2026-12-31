using System.Security.Cryptography;
using System.Net;
using Microsoft.Extensions.Configuration;

namespace GoogleHealthDashboard.Tests;

public sealed class DashboardSettingsTests
{
    [Theory]
    [InlineData("90", "90")]
    [InlineData("30", "60")]
    [InlineData("5", "4")]
    public void TimeoutsMustLeaveRoomForIndependentRequests(string sync, string request)
    {
        using var config = new ConfigurationManager
        {
            ["GoogleHealthDashboard:SyncTimeoutSeconds"] = sync,
            ["GoogleHealthDashboard:Google:TimeoutSeconds"] = request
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
        config["GoogleHealthDashboard:Endurain:TrustedBaseUrl"] = "https://fitness.local:8443/app/";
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
                ["GoogleHealthDashboard:SqlitePath"] = Path.Combine(directory.FullName, "health.sqlite"),
                ["GoogleHealthDashboard:EncryptionKey"] = Convert.ToBase64String(key)
            };
            var store = new AccountStore(new DashboardSettings(config));
            var grant = new GoogleGrant("access", "refresh", DateTimeOffset.UtcNow, [GoogleScopes.Sleep]);
            store.Save("owner", new HealthAccount(grant, "test@example.org", "UTC", []));

            foreach (var hex in new[] { Convert.ToHexStringLower(key), Convert.ToHexString(key) })
            {
                config["GoogleHealthDashboard:EncryptionKey"] = hex;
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
            using var config = new ConfigurationManager { ["GoogleHealthDashboard:EncryptionKey"] = invalid };
            var error = Assert.Throws<InvalidOperationException>(() => new DashboardSettings(config));
            Assert.Contains("EncryptionKey", error.Message);
            Assert.DoesNotContain(invalid, error.Message);
        }
    }
}
