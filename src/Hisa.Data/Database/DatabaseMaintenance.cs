using Hisa.Core.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Hisa.Data.Database;

/// <summary>
/// Keeps hisa.db small. Runs once at startup, before the services open the database: trims threat intel past its
/// retention window, switches the file to incremental auto-vacuum (one VACUUM, the first time) so deleted rows give
/// their space back, and truncates the WAL.
/// </summary>
internal static class DatabaseMaintenance
{
    internal const string RetentionDaysKey = "ThreatIntel.RetentionDays";
    /// <summary>Set once the old 30-day default has been moved down to <see cref="ThreatIntelStore.DefaultRetentionDays"/>.</summary>
    internal const string RetentionMigratedKey = "ThreatIntel.RetentionDays.Migrated";
    private const int OldDefaultRetentionDays = 30;
    private const int IncrementalAutoVacuum = 2;

    internal static async Task<string?> RunAsync(string connectionString, DateTime nowUtc, CancellationToken cancellationToken)
    {
        await using var db = new SqliteConnection(connectionString);
        await db.OpenAsync(cancellationToken);
        await ExecuteAsync(db, $"PRAGMA busy_timeout = 5000; PRAGMA journal_size_limit = {ThreatIntelStore.JournalSizeLimitBytes};", cancellationToken);

        var notes = new List<string>();
        var days = await MigrateRetentionAsync(db, cancellationToken);
        await ThreatIntelStore.CompactAsync(db, nowUtc - TimeSpan.FromDays(days), cancellationToken);

        if (await ScalarAsync(db, "PRAGMA auto_vacuum;", cancellationToken) != IncrementalAutoVacuum)
        {
            // auto_vacuum only takes effect through a VACUUM, which also hands back everything deleted so far.
            var before = await FileBytesAsync(db, cancellationToken);
            await ExecuteAsync(db, "PRAGMA wal_checkpoint(TRUNCATE);", cancellationToken);
            await ExecuteAsync(db, "PRAGMA auto_vacuum = INCREMENTAL; VACUUM;", cancellationToken);
            notes.Add($"compacted {before / (1024 * 1024)} MB to {await FileBytesAsync(db, cancellationToken) / (1024 * 1024)} MB");
        }

        await ThreatIntelStore.ReclaimSpaceAsync(db, cancellationToken);
        await ExecuteAsync(db, "PRAGMA optimize;", cancellationToken);
        return notes.Count == 0 ? null : string.Join("; ", notes);
    }

    /// <summary>The retention in days, moving a stored old default (30) down to the new one once.</summary>
    private static async Task<int> MigrateRetentionAsync(SqliteConnection db, CancellationToken cancellationToken)
    {
        await ExecuteAsync(db, SqliteDatabaseInitializer.SettingsSchema, cancellationToken);
        var stored = await ReadSettingAsync<int?>(db, RetentionDaysKey, cancellationToken);
        if (!await ReadSettingAsync<bool>(db, RetentionMigratedKey, cancellationToken))
        {
            if (stored == OldDefaultRetentionDays)
            {
                stored = ThreatIntelStore.DefaultRetentionDays;
                await WriteSettingAsync(db, RetentionDaysKey, stored.Value, cancellationToken);
            }

            await WriteSettingAsync(db, RetentionMigratedKey, true, cancellationToken);
        }

        return Math.Clamp(stored ?? ThreatIntelStore.DefaultRetentionDays, 1, 365);
    }

    private static async Task<T?> ReadSettingAsync<T>(SqliteConnection db, string key, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand();
        command.CommandText = "SELECT Value FROM Settings WHERE Key = $key LIMIT 1;";
        command.Parameters.AddWithValue("$key", key);
        if (await command.ExecuteScalarAsync(cancellationToken) is not string json || string.IsNullOrWhiteSpace(json)) return default;
        try
        {
            return JsonSerializer.Deserialize(json, SettingsJson.TypeInfo<T>(CoreJson.Default.Options));
        }
        catch (JsonException)
        {
            return default;
        }
    }

    private static async Task WriteSettingAsync<T>(SqliteConnection db, string key, T value, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand();
        command.CommandText = """
            INSERT INTO Settings(Key, Value) VALUES($key, $value)
            ON CONFLICT(Key) DO UPDATE SET Value = excluded.Value;
            """;
        command.Parameters.AddWithValue("$key", key);
        command.Parameters.AddWithValue("$value", JsonSerializer.Serialize(value, SettingsJson.TypeInfo<T>(CoreJson.Default.Options)));
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static async Task<long> FileBytesAsync(SqliteConnection db, CancellationToken cancellationToken) =>
        await ScalarAsync(db, "PRAGMA page_count;", cancellationToken) * await ScalarAsync(db, "PRAGMA page_size;", cancellationToken);

    private static async Task<long> ScalarAsync(SqliteConnection db, string sql, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken) ?? 0L);
    }

    private static async Task ExecuteAsync(SqliteConnection db, string sql, CancellationToken cancellationToken)
    {
        await using var command = db.CreateCommand();
        command.CommandText = sql;
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        do
        {
            while (await reader.ReadAsync(cancellationToken)) { }
        } while (await reader.NextResultAsync(cancellationToken));
    }
}
