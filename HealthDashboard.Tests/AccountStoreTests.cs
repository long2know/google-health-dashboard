using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace HealthDashboard.Tests;

public sealed class AccountStoreTests : IDisposable
{
    private static readonly DateOnly Start = new(2025, 2, 1);
    private readonly byte[] key = RandomNumberGenerator.GetBytes(32);
    private readonly SqliteConnection db = new(new SqliteConnectionStringBuilder
    {
        DataSource = Path.GetFullPath($"account-store-{Guid.NewGuid():N}.sqlite"),
        Pooling = false
    }.ToString());

    public AccountStoreTests() => db.Open();

    public void Dispose()
    {
        var path = db.DataSource;
        db.Dispose();
        File.Delete(path);
    }

    private AccountStore Open(byte[]? encryptionKey)
    {
        using var config = new ConfigurationManager
        {
            ["HealthDashboard:SqlitePath"] = db.DataSource,
            ["HealthDashboard:EncryptionKey"] = encryptionKey == null ? null : Convert.ToBase64String(encryptionKey)
        };
        return new AccountStore(new DashboardSettings(config));
    }

    private static HealthDay Day(int offset, double? steps = null) => new(Start.AddDays(offset), steps ?? 100 + offset);

    private static HealthAccount Account(params HealthDay[] days) => new(
        new GoogleGrant("sample-access", "sample-refresh", DateTimeOffset.UnixEpoch, [GoogleScopes.Activity]),
        "sample@example.test", "UTC", days);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void LegacyCacheMigratesOnFirstWriteWithoutLosingUnchangedDays(bool metadataOnly)
    {
        var original = SeedLegacy();
        var store = Open(key);
        var previous = store.ReadMetadata("alice")!;
        Assert.Equal(HealthAccounts.DefaultDays, previous.HistoryDays);
        Assert.Equal([Day(0), Day(1), Day(2)], previous.Days);
        Assert.Equal(previous.Days, store.Read("alice")!.Days);
        Assert.Equal([Day(1), Day(2)], store.ReadDays("alice", Start.AddDays(1), Start.AddDays(2)));
        Assert.Equal(original, AccountPayload());
        Assert.Empty(DayPayloads());

        var range = new SyncRange(Start.AddDays(1), Start.AddDays(2));
        var updated = previous with
        {
            Days = [], HistoryDays = 365, Coverage = new Dictionary<string, SyncRange[]> { ["sample-stream"] = [range] }
        };
        if (metadataOnly)
            store.SaveMetadata("alice", updated);
        else
            store.SaveChanges("alice", updated, [Day(3), Day(2, 42)], Start.AddDays(1));

        var reopened = Open(key);
        var metadata = reopened.ReadMetadata("alice")!;
        Assert.Empty(metadata.Days);
        Assert.Equal(365, metadata.HistoryDays);
        Assert.Equal(range, Assert.Single(metadata.Coverage!["sample-stream"]));
        HealthDay[] expected = metadataOnly ? [Day(0), Day(1), Day(2)] : [Day(1), Day(2, 42), Day(3)];
        Assert.Equal(expected, reopened.Read("alice")!.Days);
        Assert.Equal(expected.Select(day => day.Date), DayPayloads().Keys);
        Assert.DoesNotContain("sample-stream", Encoding.UTF8.GetString(File.ReadAllBytes(db.DataSource)));
    }

    [Fact]
    public void MovingOldWithingsReadingsOutOfGoogleRowsPreservesBothSourcesAndTheOriginalKey()
    {
        var store = Open(key);
        var day = Day(1) with { WeightKg = 70 };
        var grant = new WithingsGrant("test-access", "test-refresh", DateTimeOffset.UnixEpoch, "123");
        store.Save("alice", Account(day) with { Withings = new(grant, []) });
        var prior = new WithingsReading(DateTimeOffset.UnixEpoch, 112, 65, 3, 41);
        var data = JsonSerializer.SerializeToUtf8Bytes(day with { Withings = [prior] });
        var blob = new byte[28 + data.Length];
        byte[] identity = [255, 0, 0, 0, 0, .. "alice"u8];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(identity.AsSpan(1), day.Date.DayNumber);
        RandomNumberGenerator.Fill(blob.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(blob.AsSpan(0, 12), data, blob.AsSpan(28), blob.AsSpan(12, 16), identity);
        using var legacy = db.CreateCommand();
        legacy.CommandText = "UPDATE account_days SET payload=$value; DROP TABLE withings_days; PRAGMA user_version=0";
        legacy.Parameters.AddWithValue("$value", blob);
        legacy.ExecuteNonQuery();

        store = Open(key);
        Assert.Equal(day, Assert.Single(store.ReadDays("alice", day.Date, day.Date)));
        var migrated = Assert.Single(store.Read("alice")!.Days);
        Assert.Equal(70, migrated.WeightKg);
        Assert.Equal(prior, Assert.Single(migrated.Withings!));
        store.SaveChanges("alice", store.ReadMetadata("alice")!, [], day.Date.AddDays(1));
        var after = Assert.Single(Open(key).Read("alice")!.Days);
        Assert.Null(after.WeightKg);
        Assert.Equal(prior, Assert.Single(after.Withings!));
    }

    [Fact]
    public void ChangesOnlyRewriteDifferentValuesAndPruneBeforeTheInclusiveCutoff()
    {
        var store = Open(key);
        var detailed = Day(1) with { HourlySteps = [null, 12, 14], CardioFitnessLevel = "sample-fitness" };
        var original = Account(Day(3), Day(0), detailed, Day(2));
        store.Save("alice", original);
        var before = DayPayloads();
        var metadata = AccountPayload();
        var cutoff = Start.AddDays(1);
        store.SaveChanges("alice", store.ReadMetadata("alice")!,
            [Day(4), Day(0, 88), Day(2, 99), detailed with { HourlySteps = [null, 12, 14] }], cutoff);

        var after = DayPayloads();
        Assert.Equal(metadata, AccountPayload());
        Assert.DoesNotContain(Start, after.Keys);
        Assert.Equal(before[cutoff], after[cutoff]);
        Assert.NotEqual(before[Start.AddDays(2)], after[Start.AddDays(2)]);
        Assert.Equal(before[Start.AddDays(3)], after[Start.AddDays(3)]);
        Assert.Equal([Day(2, 99), Day(3)], store.ReadDays("alice", Start.AddDays(2), Start.AddDays(3)));
        Assert.Equal([Day(4)], store.ReadDays("alice", Start.AddDays(4), Start.AddDays(4)));

        store.SaveMetadata("alice", original with { SyncError = "retry" });
        Assert.Equal("retry", store.ReadMetadata("alice")!.SyncError);
        var saved = store.Read("alice")!;
        Assert.Equal(after.Keys, saved.Days.Select(day => day.Date));
        store.Save("alice", saved);
        Assert.Equal(after, DayPayloads());
        var disk = Encoding.UTF8.GetString(File.ReadAllBytes(db.DataSource));
        Assert.DoesNotContain("sample-refresh", disk);
        Assert.DoesNotContain("sample-fitness", disk);

        store.SaveChanges("alice", original with { LastAttempt = DateTimeOffset.UnixEpoch }, [], Start.AddDays(3));
        Assert.Equal(DateTimeOffset.UnixEpoch, store.ReadMetadata("alice")!.LastAttempt);
        Assert.Equal([Day(3), Day(4)], store.Read("alice")!.Days);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedWriteRollsBackPruningMetadataAndMigration(bool legacy)
    {
        if (legacy) SeedLegacy();
        var store = Open(key);
        if (!legacy) store.Save("alice", Account(Day(0), Day(1), Day(2)));
        var metadata = AccountPayload();
        var rows = DayPayloads();
        Execute("""
            CREATE TRIGGER fail_insert BEFORE INSERT ON account_days
            BEGIN SELECT RAISE(ABORT, 'simulated write failure'); END;
            """);

        Assert.Throws<SqliteException>(() => store.SaveChanges("alice", Account() with { LastAttempt = DateTimeOffset.UnixEpoch },
            [Day(3)], Start.AddDays(1)));
        Assert.Equal(metadata, AccountPayload());
        Assert.Equal(rows, DayPayloads());
        Assert.Equal([Day(0), Day(1), Day(2)], Open(key).Read("alice")!.Days);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DayAuthenticationIsBoundToOwnerAndIndexButOtherWindowsRemainReadable(bool moveOwner)
    {
        var store = Open(key);
        store.Save("alice", Account(Day(1), Day(2)));
        store.Save("bob", Account(Day(0)));
        Execute(moveOwner
            ? "UPDATE account_days SET owner='alice' WHERE owner='bob'"
            : "UPDATE account_days SET day=day-1 WHERE owner='alice' AND day=(SELECT min(day) FROM account_days WHERE owner='alice')");

        var reopened = Open(key);
        var metadata = reopened.ReadMetadata("alice")!;
        reopened.SaveMetadata("alice", metadata with { SyncError = "retry" });
        reopened.SaveChanges("alice", metadata, [Day(2, 25)], Start);
        Assert.Equal([Day(2, 25)], reopened.ReadDays("alice", Start.AddDays(2), Start.AddDays(2)));
        Assert.ThrowsAny<CryptographicException>(() => reopened.ReadDays("alice", Start, Start));
        Assert.ThrowsAny<CryptographicException>(() => reopened.Read("alice"));
    }

    [Fact]
    public void FullReplacementAndDeletionAffectOnlyTheSelectedOwner()
    {
        var store = Open(key);
        store.Save("alice", Account(Day(0), Day(1), Day(2)));
        store.Save("bob", Account(Day(0, 77)));
        Assert.ThrowsAny<CryptographicException>(() => Open(RandomNumberGenerator.GetBytes(32)));
        Assert.Throws<InvalidOperationException>(() => Open(null));

        store.Save("alice", Account(Day(1)));
        Assert.Equal([Day(1)], store.Read("alice")!.Days);
        store.Delete("alice");
        Assert.Empty(DayPayloads());
        Assert.Null(store.Read("alice"));
        Assert.Empty(store.ReadDays("alice", Start, Start.AddDays(2)));
        Assert.Equal("bob", Assert.Single(store.Owners()));
        Assert.Equal([Day(0, 77)], store.Read("bob")!.Days);
        store.Save("bob", Account());
        Assert.Empty(store.Read("bob")!.Days);
    }

    [Fact]
    public void NewAccountCannotInheritOrphanedDays()
    {
        var store = Open(key);
        store.Save("alice", Account(Day(0)));
        Execute("PRAGMA foreign_keys=OFF; DELETE FROM accounts;");
        Assert.Single(DayPayloads());
        store.SaveMetadata("alice", Account());
        Assert.Empty(store.Read("alice")!.Days);
    }

    private byte[] SeedLegacy()
    {
        var account = Account(Day(2), Day(0), Day(1));
        var bytes = JsonSerializer.SerializeToUtf8Bytes(new { account.Grant, account.Email, account.TimeZone, account.Days });
        var payload = new byte[12 + 16 + bytes.Length];
        RandomNumberGenerator.Fill(payload.AsSpan(0, 12));
        using var aes = new AesGcm(key, 16);
        aes.Encrypt(payload.AsSpan(0, 12), bytes, payload.AsSpan(28), payload.AsSpan(12, 16), "alice"u8);
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE accounts (owner TEXT PRIMARY KEY, payload BLOB NOT NULL);
            INSERT INTO accounts VALUES ('alice', $payload);
            """;
        command.Parameters.AddWithValue("$payload", payload);
        command.ExecuteNonQuery();
        return payload;
    }

    private byte[] AccountPayload()
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT payload FROM accounts WHERE owner='alice'";
        return (byte[])command.ExecuteScalar()!;
    }

    private Dictionary<DateOnly, byte[]> DayPayloads()
    {
        using var command = db.CreateCommand();
        command.CommandText = "SELECT day, payload FROM account_days WHERE owner='alice' ORDER BY day";
        using var rows = command.ExecuteReader();
        var result = new Dictionary<DateOnly, byte[]>();
        while (rows.Read()) result.Add(DateOnly.FromDayNumber(rows.GetInt32(0)), (byte[])rows[1]);
        return result;
    }

    private void Execute(string sql)
    {
        using var command = db.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }
}
