using System.Security.Cryptography;
using Microsoft.Extensions.Configuration;

namespace GoogleHealthDashboard.Tests;

public sealed class DashboardSettingsTests
{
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
