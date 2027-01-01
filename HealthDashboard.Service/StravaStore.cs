using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace HealthDashboard;

internal sealed record StravaHistory(Guid ConnectionId, Guid? InboxId = null,
    DateTimeOffset? LastImportedAt = null, int LastImportCount = 0);

internal sealed partial class AccountStore
{
    private static byte[] StravaKey(Guid connection, string id) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{connection:N}:{id}"));

    private static byte[] StravaIdentity(string owner, byte[] key) =>
        [.. Encoding.UTF8.GetBytes("strava:" + owner), .. key];

    private static List<ImportedWorkout> ReadStrava(SqliteTransaction transaction, string owner, AesGcm aes,
        HealthAccount account)
    {
        using var command = Command(transaction, owner, "SELECT activity, payload FROM strava_activities WHERE owner=$owner");
        using var rows = command.ExecuteReader();
        var zone = TimeZoneInfo.FindSystemTimeZoneById(account.TimeZone);
        var sessions = new List<ImportedWorkout>();
        while (rows.Read())
        {
            var key = (byte[])rows[0];
            using var plain = Decrypt(aes, StravaIdentity(owner, key), (byte[])rows[1]);
            var activity = plain.Read<StravaActivity>();
            if (!key.AsSpan().SequenceEqual(StravaKey(account.Strava!.ConnectionId, activity.Id)))
                throw new InvalidDataException();
            sessions.Add(activity.ToWorkout(zone));
        }
        return sessions;
    }

    internal void ClearStrava(string owner, HealthAccount account) =>
        Save(owner, account with { Strava = null }, [], false, (transaction, _) =>
        {
            using var remove = Command(transaction, owner, "DELETE FROM strava_activities WHERE owner=$owner");
            remove.ExecuteNonQuery();
        });

    internal void ImportStrava(string owner, HealthAccount account, IReadOnlyCollection<StravaActivity> activities,
        CancellationToken ct) =>
        Save(owner, account, [], false, (transaction, aes) =>
        {
            // A file or notification is a partial set, never evidence that absent activities were deleted.
            using var read = Command(transaction, owner, "SELECT payload FROM strava_activities WHERE owner=$owner AND activity=$id");
            var readKey = read.Parameters.Add("$id", SqliteType.Blob);
            using var write = Command(transaction, owner, """
                INSERT INTO strava_activities(owner,activity,payload) VALUES ($owner,$id,$payload)
                ON CONFLICT(owner,activity) DO UPDATE SET payload=excluded.payload
                """);
            var writeKey = write.Parameters.Add("$id", SqliteType.Blob);
            var payload = write.Parameters.Add("$payload", SqliteType.Blob);
            foreach (var activity in activities)
            {
                ct.ThrowIfCancellationRequested();
                var key = StravaKey(account.Strava!.ConnectionId, activity.Id);
                var identity = StravaIdentity(owner, key);
                readKey.Value = key;
                using var previous = read.ExecuteScalar() is byte[] bytes ? Decrypt(aes, identity, bytes) : null;
                var summary = previous == null ? activity : activity.WithFallback(previous.Read<StravaActivity>());
                if (EncryptIfChanged(aes, identity, summary, previous) is not { } data) continue;
                writeKey.Value = key;
                payload.Value = data;
                write.ExecuteNonQuery();
            }
        });
}
