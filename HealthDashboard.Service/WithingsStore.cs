using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace HealthDashboard;

internal sealed partial class AccountStore
{
    private void MigrateWithings()
    {
        // v0.7 stored Withings in Google day rows. Each account moves atomically and can be retried.
        foreach (var owner in Owners())
            if (ReadMetadata(owner)?.Withings != null && Read(owner) is { } account)
                Save(owner, account);
    }

    private static byte[] WithingsIdentity(string owner) => Encoding.UTF8.GetBytes("withings:" + owner);

    private static HealthDay[] WithMeasurements(SqliteTransaction transaction, string owner, AesGcm aes,
        IReadOnlyList<HealthDay> days)
    {
        using var command = Command(transaction, owner, "SELECT day, payload FROM withings_days WHERE owner=$owner");
        using var rows = command.ExecuteReader();
        var calendar = days.ToDictionary(day => day.Date);
        var identity = WithingsIdentity(owner);
        while (rows.Read())
        {
            var index = rows.GetInt32(0);
            var date = DateOnly.FromDayNumber(index);
            using var plain = Decrypt(aes, DayIdentity(identity, index), (byte[])rows[1]);
            calendar[date] = (calendar.GetValueOrDefault(date) ?? new HealthDay(date)) with
            {
                Withings = plain.Read<WithingsReading[]>()
            };
        }
        return calendar.Values.OrderBy(day => day.Date).ToArray();
    }

    internal void SaveMeasurements(string owner, HealthAccount account, SyncRange range, DateOnly oldest,
        Dictionary<int, WithingsReading[]> readings) =>
        Save(owner, account, [], DateOnly.MinValue, false,
            (transaction, aes) => WriteMeasurements(transaction, owner, aes, readings, range, oldest));

    private static void WriteMeasurements(SqliteTransaction transaction, string owner, AesGcm aes,
        Dictionary<int, WithingsReading[]> readings, SyncRange range, DateOnly oldest)
    {
        using var prune = Command(transaction, owner, """
            DELETE FROM withings_days WHERE owner=$owner AND
              (day < $oldest OR (day BETWEEN $from AND $through AND day NOT IN (SELECT value FROM json_each($days))))
            """);
        prune.Parameters.AddWithValue("$oldest", oldest.DayNumber);
        prune.Parameters.AddWithValue("$from", range.From.DayNumber);
        prune.Parameters.AddWithValue("$through", range.Through.DayNumber);
        prune.Parameters.AddWithValue("$days", JsonSerializer.Serialize(readings.Keys));
        prune.ExecuteNonQuery();
        if (readings.Count > 0) WriteDays(transaction, owner, aes, WithingsIdentity(owner), readings, withings: true);
    }
}
