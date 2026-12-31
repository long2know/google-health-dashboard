using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace GoogleHealthDashboard;

internal sealed record GoogleGrant(string AccessToken, string RefreshToken, DateTimeOffset ExpiresAt, string[] Scopes);
internal sealed record EndurainConnection(string BaseUrl, string ApiKey);
internal sealed record SyncIssue(string Operation, int? Status, string Reason);
internal sealed record SyncAttempt(DateTimeOffset At, string Trigger, string Outcome, long DurationMs, IReadOnlyList<SyncIssue> Issues,
    int? WindowDays = null, int Retries = 0, int? CompletedStreams = null, int? HistoryDaysRead = null);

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
    EndurainConnection? Endurain = null,
    int HistoryDays = HealthAccounts.DefaultDays,
    IReadOnlyDictionary<string, SyncRange[]>? Coverage = null,
    WithingsConnection? Withings = null,
    WithingsPending? PendingWithings = null);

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
            ForeignKeys = true,
            Pooling = false
        }.ToString();
        using var db = Open();
        using var command = db.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS accounts (owner TEXT PRIMARY KEY, payload BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS account_days (
                owner TEXT NOT NULL REFERENCES accounts(owner) ON DELETE CASCADE,
                day INTEGER NOT NULL,
                payload BLOB NOT NULL,
                PRIMARY KEY (owner, day)
            ) WITHOUT ROWID;
            """;
        command.ExecuteNonQuery();
        command.CommandText = "SELECT owner FROM accounts LIMIT 1";
        if (command.ExecuteScalar() is string owner)
            ReadMetadata(owner);
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        db.Open();
        return db;
    }

    private AesGcm Cipher() => new(key ?? throw new InvalidOperationException(
        "The existing dashboard database requires its original EncryptionKey."), TagSize);

    private static SqliteCommand Command(SqliteTransaction transaction, string owner, string sql)
    {
        var command = transaction.Connection!.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.Parameters.AddWithValue("$owner", owner);
        return command;
    }

    private static byte[]? AccountPayload(SqliteTransaction transaction, string owner)
    {
        using var command = Command(transaction, owner, "SELECT payload FROM accounts WHERE owner = $owner");
        return (byte[]?)command.ExecuteScalar();
    }

    private static byte[] DayIdentity(byte[] owner, int day)
    {
        // 0xff cannot occur in the UTF-8 owner used as associated data for account records.
        byte[] identity = [0xff, 0, 0, 0, 0, .. owner];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(identity.AsSpan(1), day);
        return identity;
    }

    private sealed class Plaintext(byte[] bytes) : IDisposable
    {
        internal byte[] Bytes => bytes;
        internal T Read<T>() => JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException();
        public void Dispose() => CryptographicOperations.ZeroMemory(bytes);
    }

    private static Plaintext Decrypt(AesGcm aes, byte[] identity, byte[] blob)
    {
        if (blob.Length < NonceSize + TagSize) throw new InvalidDataException();
        var plain = new byte[blob.Length - NonceSize - TagSize];
        aes.Decrypt(blob.AsSpan(0, NonceSize), blob.AsSpan(NonceSize + TagSize),
            blob.AsSpan(NonceSize, TagSize), plain, identity);
        return new Plaintext(plain);
    }

    private static byte[]? EncryptIfChanged<T>(AesGcm aes, byte[] identity, T value, Plaintext? previous)
    {
        using var plain = new Plaintext(JsonSerializer.SerializeToUtf8Bytes(value));
        if (previous != null && plain.Bytes.AsSpan().SequenceEqual(previous.Bytes)) return null;

        var blob = new byte[NonceSize + TagSize + plain.Bytes.Length];
        var nonce = blob.AsSpan(0, NonceSize);
        RandomNumberGenerator.Fill(nonce);
        aes.Encrypt(nonce, plain.Bytes, blob.AsSpan(NonceSize + TagSize), blob.AsSpan(NonceSize, TagSize), identity);
        return blob;
    }

    internal HealthAccount? ReadMetadata(string owner) => Read(owner, range: null);

    internal HealthAccount? Read(string owner) => Read(owner, new(DateOnly.MinValue, DateOnly.MaxValue));

    internal IReadOnlyList<HealthDay> ReadDays(string owner, DateOnly from, DateOnly through) =>
        Read(owner, new(from, through))?.Days ?? [];

    private HealthAccount? Read(string owner, SyncRange? range)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction(deferred: true);
        if (AccountPayload(transaction, owner) is not { } blob) return null;

        using var aes = Cipher();
        var identity = Encoding.UTF8.GetBytes(owner);
        using var metadata = Decrypt(aes, identity, blob);
        var account = metadata.Read<HealthAccount>();
        if (account.Days.Count > 0)
        {
            var legacy = range == null ? account.Days
                : account.Days.Where(day => day.Date >= range.From && day.Date <= range.Through);
            account = account with { Days = legacy.OrderBy(day => day.Date).ToArray() };
        }
        else if (range != null)
        {
            using var command = Command(transaction, owner, """
                SELECT day, payload FROM account_days WHERE owner = $owner AND day BETWEEN $from AND $through ORDER BY day
                """);
            command.Parameters.AddWithValue("$from", range.From.DayNumber);
            command.Parameters.AddWithValue("$through", range.Through.DayNumber);
            using var rows = command.ExecuteReader();
            var days = new List<HealthDay>();
            while (rows.Read())
            {
                var index = rows.GetInt32(0);
                using var plain = Decrypt(aes, DayIdentity(identity, index), (byte[])rows[1]);
                var day = plain.Read<HealthDay>();
                if (day.Date.DayNumber != index) throw new InvalidDataException();
                days.Add(day);
            }
            account = account with { Days = days };
        }
        transaction.Commit();
        return account;
    }

    internal void Save(string owner, HealthAccount account) =>
        Save(owner, account, account.Days, DateOnly.MinValue, replace: true);

    internal void SaveMetadata(string owner, HealthAccount account) =>
        Save(owner, account, [], DateOnly.MinValue, replace: false);

    internal void SaveChanges(string owner, HealthAccount account, IReadOnlyList<HealthDay> changedDays, DateOnly oldest) =>
        Save(owner, account, changedDays, oldest, replace: false);

    private void Save(string owner, HealthAccount account, IReadOnlyList<HealthDay> changedDays, DateOnly oldest, bool replace)
    {
        using var db = Open();
        using var transaction = db.BeginTransaction();
        using var aes = Cipher();
        var identity = Encoding.UTF8.GetBytes(owner);
        var legacy = WriteMetadata(transaction, owner, aes, identity, account);
        var days = new Dictionary<int, HealthDay>();
        foreach (var day in replace ? changedDays : legacy.Concat(changedDays))
            if (day.Date >= oldest) days[day.Date.DayNumber] = day;

        if (replace)
        {
            using var remove = Command(transaction, owner, """
                DELETE FROM account_days WHERE owner = $owner AND day NOT IN (SELECT value FROM json_each($days))
                """);
            remove.Parameters.AddWithValue("$days", JsonSerializer.Serialize(days.Keys));
            remove.ExecuteNonQuery();
        }
        else if (oldest != DateOnly.MinValue)
        {
            using var prune = Command(transaction, owner, "DELETE FROM account_days WHERE owner = $owner AND day < $oldest");
            prune.Parameters.AddWithValue("$oldest", oldest.DayNumber);
            prune.ExecuteNonQuery();
        }
        if (days.Count > 0) WriteDays(transaction, owner, aes, identity, days);
        transaction.Commit();
    }

    private static IReadOnlyList<HealthDay> WriteMetadata(SqliteTransaction transaction, string owner, AesGcm aes,
        byte[] identity, HealthAccount account)
    {
        var blob = AccountPayload(transaction, owner);
        using var previous = blob == null ? null : Decrypt(aes, identity, blob);
        var payload = EncryptIfChanged(aes, identity, account with { Days = [] }, previous);
        if (payload == null) return [];

        // A 0.6.0 account owns its entire cache inline until this transaction commits.
        var legacy = previous?.Read<HealthAccount>().Days ?? [];
        if (previous == null || legacy.Count > 0)
        {
            using var clear = Command(transaction, owner, "DELETE FROM account_days WHERE owner = $owner");
            clear.ExecuteNonQuery();
        }
        using var command = Command(transaction, owner, """
            INSERT INTO accounts(owner,payload) VALUES ($owner,$payload)
            ON CONFLICT(owner) DO UPDATE SET payload=excluded.payload
            """);
        command.Parameters.AddWithValue("$payload", payload);
        command.ExecuteNonQuery();
        return legacy;
    }

    private static void WriteDays(SqliteTransaction transaction, string owner, AesGcm aes, byte[] identity,
        Dictionary<int, HealthDay> days)
    {
        using var read = Command(transaction, owner, "SELECT payload FROM account_days WHERE owner = $owner AND day = $day");
        var readIndex = read.Parameters.Add("$day", SqliteType.Integer);
        using var write = Command(transaction, owner, """
            INSERT INTO account_days(owner,day,payload) VALUES ($owner,$day,$payload)
            ON CONFLICT(owner,day) DO UPDATE SET payload=excluded.payload
            """);
        var writeIndex = write.Parameters.Add("$day", SqliteType.Integer);
        var value = write.Parameters.Add("$payload", SqliteType.Blob);
        foreach (var (index, day) in days)
        {
            var dayIdentity = DayIdentity(identity, index);
            readIndex.Value = index;
            using var previous = read.ExecuteScalar() is byte[] blob ? Decrypt(aes, dayIdentity, blob) : null;
            var payload = EncryptIfChanged(aes, dayIdentity, day, previous);
            if (payload == null) continue;
            writeIndex.Value = index;
            value.Value = payload;
            write.ExecuteNonQuery();
        }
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
