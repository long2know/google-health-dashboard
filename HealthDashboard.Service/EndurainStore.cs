using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;

namespace HealthDashboard;

internal sealed record EndurainHistory(Guid ConnectionId, SyncRange[] Coverage,
    DateTimeOffset? LastAttempt = null, DateTimeOffset? LastSyncedAt = null, string? Error = null,
    string? Cursor = null, bool UseList = false, DateOnly? RebuildingFrom = null, bool HasMore = false,
    int? HistoryDays = null, bool IncludesMaxBpm = false)
{
    internal EndurainHistory Restart() => new(ConnectionId, [], LastSyncedAt: LastSyncedAt,
        HistoryDays: HistoryDays, IncludesMaxBpm: true);
}

internal sealed partial class AccountStore
{
    private static byte[] ActivityKey(Guid connectionId, Guid id) =>
        SHA256.HashData(Encoding.UTF8.GetBytes($"{connectionId:N}:{id:N}"));

    private static byte[] ActivityIdentity(string owner, byte[] key, int day) =>
        DayIdentity([.. Encoding.UTF8.GetBytes("endurain:" + owner), .. key], day);

    private static List<EndurainSession> ReadActivities(SqliteTransaction transaction, string owner, AesGcm aes, Guid connectionId)
    {
        using var command = Command(transaction, owner,
            "SELECT day, activity, payload FROM endurain_activities WHERE owner=$owner ORDER BY day");
        using var rows = command.ExecuteReader();
        var sessions = new List<EndurainSession>();
        while (rows.Read())
        {
            var index = rows.GetInt32(0);
            var key = (byte[])rows[1];
            using var plain = Decrypt(aes, ActivityIdentity(owner, key, index), (byte[])rows[2]);
            var session = plain.Read<EndurainSession>();
            if (session.Date.DayNumber != index || !key.AsSpan().SequenceEqual(ActivityKey(connectionId, session.Id)))
                throw new InvalidDataException();
            sessions.Add(session);
        }
        return sessions;
    }

    internal void ReplaceEndurain(string owner, HealthAccount account) =>
        Save(owner, account, [], DateOnly.MinValue, false, (transaction, _) =>
        {
            using var remove = Command(transaction, owner, "DELETE FROM endurain_activities WHERE owner=$owner");
            remove.ExecuteNonQuery();
        });

    internal void SaveActivities(string owner, HealthAccount account, DateOnly oldest,
        IReadOnlyDictionary<Guid, EndurainSession?> changes, bool beginSnapshot, bool finishSnapshot, SyncRange? range = null) =>
        Save(owner, account, [], DateOnly.MinValue, false, (transaction, aes) =>
        {
            var connectionId = account.EndurainSync!.ConnectionId;
            using var prune = Command(transaction, owner, "DELETE FROM endurain_activities WHERE owner=$owner AND day < $oldest");
            prune.Parameters.AddWithValue("$oldest", oldest.DayNumber);
            prune.ExecuteNonQuery();
            // A fresh cursor walks the whole inventory. Don't infer deletions until the final page.
            if (beginSnapshot) Mark("UPDATE endurain_activities SET seen=0 WHERE owner=$owner");
            using var remove = Command(transaction, owner, "DELETE FROM endurain_activities WHERE owner=$owner AND activity=$id");
            using var write = Command(transaction, owner, """
                INSERT INTO endurain_activities(owner,activity,day,payload,seen) VALUES ($owner,$id,$day,$payload,1)
                ON CONFLICT(owner,activity) DO UPDATE SET day=excluded.day,payload=excluded.payload,seen=1
                """);
            var deleteKey = remove.Parameters.Add("$id", SqliteType.Blob);
            var writeKey = write.Parameters.Add("$id", SqliteType.Blob);
            var day = write.Parameters.Add("$day", SqliteType.Integer);
            var payload = write.Parameters.Add("$payload", SqliteType.Blob);
            foreach (var (id, session) in changes)
            {
                var key = ActivityKey(connectionId, id);
                if (session == null || session.Date < oldest)
                {
                    deleteKey.Value = key;
                    remove.ExecuteNonQuery();
                    continue;
                }
                if (id != session.Id || range != null && (session.Date < range.From || session.Date > range.Through))
                    throw new InvalidDataException();
                var index = session.Date.DayNumber;
                writeKey.Value = key;
                day.Value = index;
                payload.Value = EncryptIfChanged(aes, ActivityIdentity(owner, key, index), session, null)!;
                write.ExecuteNonQuery();
            }
            if (finishSnapshot) Mark("DELETE FROM endurain_activities WHERE owner=$owner AND seen=0");

            void Mark(string sql)
            {
                if (range != null) sql += " AND day BETWEEN $from AND $through";
                using var command = Command(transaction, owner, sql);
                if (range != null)
                {
                    command.Parameters.AddWithValue("$from", range.From.DayNumber);
                    command.Parameters.AddWithValue("$through", range.Through.DayNumber);
                }
                command.ExecuteNonQuery();
            }
        });
}
