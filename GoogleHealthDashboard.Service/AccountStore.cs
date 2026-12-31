using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GoogleHealthDashboard;

internal sealed record GoogleGrant(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, string[] Scopes);
internal sealed record EndurainConnection(string BaseUrl, string ApiKey);
internal sealed record SyncIssue(string Operation, int? Status, string Reason);
internal sealed record SyncAttempt(DateTimeOffset At, string Trigger, string Outcome, long DurationMs, IReadOnlyList<SyncIssue> Issues,
    int? WindowDays = null, int Retries = 0, int? CompletedStreams = null);

internal sealed record HealthAccount(
    GoogleGrant Grant,
    string Email,
    string TimeZone,
    IReadOnlyList<HealthDay> Days,
    DateTimeOffset? LastSyncedAt = null,
    DateTimeOffset? LastAttempt = null,
    string? SyncError = null,
    bool ReconnectRequired = false,
    string? SyncAction = null,
    IReadOnlyList<SyncAttempt>? SyncHistory = null,
    DashboardLayout? Layout = null,
    IReadOnlyList<AndroidReadings>? AndroidDays = null,
    IReadOnlyDictionary<string, WorkoutLinks>? WorkoutLinks = null,
    EndurainConnection? Endurain = null);

internal sealed class AccountStore
{
    private const int NonceSize = 12;
    private const int TagSize = 16;
    private readonly string connectionString;
    private readonly byte[]? key;

    public AccountStore(DashboardSettings settings)
    {
        key = settings.EncryptionKey;
        Directory.CreateDirectory(Path.GetDirectoryName(settings.SqlitePath)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = settings.SqlitePath,
            Pooling = false
        }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "CREATE TABLE IF NOT EXISTS accounts (owner TEXT PRIMARY KEY, payload BLOB NOT NULL)";
        command.ExecuteNonQuery();
        command.CommandText = "SELECT owner FROM accounts LIMIT 1";
        if (command.ExecuteScalar() is string owner)
            Read(owner);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    private AesGcm Cipher() => new(key ?? throw new InvalidOperationException(
        "The existing dashboard database requires its original EncryptionKey."), TagSize);

    internal HealthAccount? Read(string owner)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT payload FROM accounts WHERE owner = $owner";
        command.Parameters.AddWithValue("$owner", owner);
        if (command.ExecuteScalar() is not byte[] blob)
            return null;

        using var aes = Cipher();
        var plain = new byte[blob.Length - NonceSize - TagSize];
        try
        {
            aes.Decrypt(blob.AsSpan(0, NonceSize), blob.AsSpan(NonceSize + TagSize),
                blob.AsSpan(NonceSize, TagSize), plain, Encoding.UTF8.GetBytes(owner));
            return JsonSerializer.Deserialize<HealthAccount>(plain) ?? throw new InvalidDataException();
        }
        finally { CryptographicOperations.ZeroMemory(plain); }
    }

    internal void Save(string owner, HealthAccount account)
    {
        using var aes = Cipher();
        var plain = JsonSerializer.SerializeToUtf8Bytes(account);
        var blob = new byte[NonceSize + TagSize + plain.Length];
        try
        {
            var nonce = blob.AsSpan(0, NonceSize);
            RandomNumberGenerator.Fill(nonce);
            // Authenticate the owner too, so a row cannot be reassigned to another account.
            aes.Encrypt(nonce, plain, blob.AsSpan(NonceSize + TagSize),
                blob.AsSpan(NonceSize, TagSize), Encoding.UTF8.GetBytes(owner));
        }
        finally { CryptographicOperations.ZeroMemory(plain); }

        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO accounts(owner,payload) VALUES ($owner,$payload)
            ON CONFLICT(owner) DO UPDATE SET payload=excluded.payload
            """;
        command.Parameters.AddWithValue("$owner", owner);
        command.Parameters.AddWithValue("$payload", blob);
        command.ExecuteNonQuery();
    }

    internal void Delete(string owner)
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "DELETE FROM accounts WHERE owner = $owner";
        command.Parameters.AddWithValue("$owner", owner);
        command.ExecuteNonQuery();
    }

    internal List<string> Owners()
    {
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT owner FROM accounts";
        using var rows = command.ExecuteReader();
        var result = new List<string>();
        while (rows.Read())
            result.Add(rows.GetString(0));
        return result;
    }
}
