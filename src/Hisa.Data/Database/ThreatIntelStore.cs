using Hisa.Core.Json;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Microsoft.Data.Sqlite;

namespace Hisa.Data.Database;

/// <summary>Hostile sightings, co-sightings, pilot profiles and immutable ESI killmails, in hisa.db.</summary>
public sealed class ThreatIntelStore(string connectionString) : IHostileSightingStore, IDisposable
{
    /// <summary>How long threat intel is kept unless the user picks otherwise: only what was seen recently matters.</summary>
    public const int DefaultRetentionDays = 2;
    /// <summary>The WAL is cut back to this after a checkpoint, so one burst of writes can't leave a huge file behind.</summary>
    internal const long JournalSizeLimitBytes = 32L * 1024 * 1024;

    private const string CoSightingTable = """
        CREATE TABLE IF NOT EXISTS HostileCoSighting (
            CharacterA INTEGER NOT NULL,
            CharacterB INTEGER NOT NULL,
            Stamp INTEGER NOT NULL,
            Source INTEGER NOT NULL,
            PRIMARY KEY (CharacterA, CharacterB, Stamp)
        ) WITHOUT ROWID;
        CREATE INDEX IF NOT EXISTS IX_HostileCoSighting_B ON HostileCoSighting(CharacterB, Stamp);
        CREATE INDEX IF NOT EXISTS IX_HostileCoSighting_Stamp ON HostileCoSighting(Stamp);
        """;

    private const string Schema = CoSightingTable + """
        CREATE TABLE IF NOT EXISTS HostileSighting (
            Id INTEGER PRIMARY KEY AUTOINCREMENT,
            CharacterId INTEGER NULL,
            Name TEXT NOT NULL,
            SystemId INTEGER NOT NULL,
            SystemName TEXT NOT NULL,
            Stamp INTEGER NOT NULL,
            Source INTEGER NOT NULL,
            ReportKey TEXT NOT NULL,
            ShipTypeId INTEGER NULL,
            ReportedCount INTEGER NOT NULL,
            KillmailId INTEGER NULL,
            IsVictim INTEGER NOT NULL,
            Reporter TEXT NULL,
            KillmailRole TEXT NULL,
            AlliedCount INTEGER NULL,
            UNIQUE (ReportKey, Name)
        );
        CREATE INDEX IF NOT EXISTS IX_HostileSighting_Character ON HostileSighting(CharacterId, Stamp);
        CREATE INDEX IF NOT EXISTS IX_HostileSighting_System ON HostileSighting(SystemId, Stamp);
        CREATE INDEX IF NOT EXISTS IX_HostileSighting_Stamp ON HostileSighting(Stamp);
        CREATE TABLE IF NOT EXISTS PilotProfileCache (
            CharacterId INTEGER PRIMARY KEY,
            Value TEXT NOT NULL,
            FetchedStamp INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS KillmailCache (
            KillmailId INTEGER PRIMARY KEY,
            Hash TEXT NOT NULL,
            Value TEXT NOT NULL,
            Stamp INTEGER NOT NULL
        );
        CREATE TABLE IF NOT EXISTS KillmailParticipant (
            KillmailId INTEGER NOT NULL,
            CharacterId INTEGER NOT NULL,
            Name TEXT NULL,
            CorporationId INTEGER NULL,
            AllianceId INTEGER NULL,
            ShipTypeId INTEGER NULL,
            IsVictim INTEGER NOT NULL,
            SystemId INTEGER NOT NULL,
            Stamp INTEGER NOT NULL,
            PRIMARY KEY (KillmailId, CharacterId)
        );
        CREATE INDEX IF NOT EXISTS IX_KillmailParticipant_Stamp ON KillmailParticipant(Stamp);
        CREATE TABLE IF NOT EXISTS TypeGroupCache (
            TypeId INTEGER PRIMARY KEY,
            GroupId INTEGER NOT NULL
        );
        """;

    private readonly SemaphoreSlim _writeGate = new(1);

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var command = db.CreateCommand();
        command.CommandText = Schema;
        await command.ExecuteNonQueryAsync(cancellationToken);

        // Databases created before these columns existed.
        foreach (var (column, type) in new[] { ("Reporter", "TEXT"), ("KillmailRole", "TEXT"), ("AlliedCount", "INTEGER") })
        {
            await using var columns = db.CreateCommand();
            columns.CommandText = $"SELECT COUNT(*) FROM pragma_table_info('HostileSighting') WHERE name = '{column}'";
            if (Convert.ToInt64(await columns.ExecuteScalarAsync(cancellationToken)) != 0) continue;
            await using var alter = db.CreateCommand();
            alter.CommandText = $"ALTER TABLE HostileSighting ADD COLUMN {column} {type} NULL";
            await alter.ExecuteNonQueryAsync(cancellationToken);
        }
    }

    public async Task AddSightingsAsync(
        IReadOnlyList<HostileSighting> sightings,
        IReadOnlyList<HostileCoSighting> coSightings,
        CancellationToken cancellationToken = default)
    {
        if (sightings.Count == 0 && coSightings.Count == 0) return;
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            await using var transaction = (SqliteTransaction)await db.BeginTransactionAsync(cancellationToken);
            foreach (var s in sightings)
            {
                await using var insert = Create(db, transaction, """
                    INSERT OR IGNORE INTO HostileSighting
                        (CharacterId, Name, SystemId, SystemName, Stamp, Source, ReportKey, ShipTypeId, ReportedCount, KillmailId, IsVictim, Reporter, KillmailRole, AlliedCount)
                    VALUES ($cid, $name, $sys, $sysName, $stamp, $source, $key, $ship, $count, $km, $victim, $reporter, $role, $allied)
                    """,
                    ("$cid", s.CharacterId), ("$name", s.Name), ("$sys", s.SystemId), ("$sysName", s.SystemName),
                    ("$stamp", ToStamp(s.TimestampUtc)), ("$source", (int)s.Source), ("$key", s.ReportKey),
                    ("$ship", s.ShipTypeId), ("$count", s.ReportedCount), ("$km", s.KillmailId), ("$victim", s.IsVictim ? 1 : 0),
                    ("$reporter", s.Reporter), ("$role", s.KillmailRole), ("$allied", s.AlliedCount));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            foreach (var c in coSightings)
            {
                var (a, b) = c.CharacterA <= c.CharacterB ? (c.CharacterA, c.CharacterB) : (c.CharacterB, c.CharacterA);
                if (a == b) continue;
                await using var insert = Create(db, transaction, """
                    INSERT OR IGNORE INTO HostileCoSighting (CharacterA, CharacterB, Stamp, Source)
                    VALUES ($a, $b, $stamp, $source)
                    """, ("$a", a), ("$b", b), ("$stamp", ToStamp(c.TimestampUtc)), ("$source", (int)c.Source));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public Task<IReadOnlyList<HostileSighting>> GetSightingsSinceAsync(DateTime sinceUtc, int limit, CancellationToken cancellationToken = default) =>
        QuerySightingsAsync("WHERE Stamp >= $since ORDER BY Stamp DESC LIMIT $limit",
            cancellationToken, ("$since", ToStamp(sinceUtc)), ("$limit", limit));

    public Task<IReadOnlyList<HostileSighting>> GetCharacterSightingsAsync(long characterId, int limit, CancellationToken cancellationToken = default) =>
        QuerySightingsAsync("WHERE CharacterId = $cid ORDER BY Stamp DESC LIMIT $limit",
            cancellationToken, ("$cid", characterId), ("$limit", limit));

    public async Task<IReadOnlyList<(long CharacterId, int Count)>> GetCompanionsAsync(
        long characterId, DateTime sinceUtc, int limit, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var command = Create(db, null, """
            SELECT Other, COUNT(*) AS Seen FROM (
                SELECT CharacterB AS Other FROM HostileCoSighting WHERE CharacterA = $cid AND Stamp >= $since
                UNION ALL
                SELECT CharacterA AS Other FROM HostileCoSighting WHERE CharacterB = $cid AND Stamp >= $since
            ) GROUP BY Other ORDER BY Seen DESC LIMIT $limit
            """, ("$cid", characterId), ("$since", ToStamp(sinceUtc)), ("$limit", limit));
        var result = new List<(long, int)>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add((reader.GetInt64(0), reader.GetInt32(1)));
        }

        return result;
    }

    public async Task<IReadOnlyList<HostileCoSighting>> GetCoSightingsAmongAsync(
        IReadOnlyCollection<long> characterIds, DateTime sinceUtc, CancellationToken cancellationToken = default)
    {
        if (characterIds.Count < 2) return [];
        await using var db = await OpenAsync(cancellationToken);
        await using var command = Create(db, null, """
            SELECT CharacterA, CharacterB, Stamp, Source FROM HostileCoSighting
            WHERE Stamp >= $since
              AND CharacterA IN (SELECT value FROM json_each($ids))
              AND CharacterB IN (SELECT value FROM json_each($ids))
            """, ("$since", ToStamp(sinceUtc)), ("$ids", JsonSerializer.Serialize(characterIds.ToArray(), CoreJson.Default.Int64Array)));
        var rows = new List<(long A, long B, long Stamp, int Source)>();
        await using (var reader = await command.ExecuteReaderAsync(cancellationToken))
        {
            while (await reader.ReadAsync(cancellationToken))
            {
                rows.Add((reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt32(3)));
            }
        }

        // How many pilots each report or mail side named (all of them, not only these characters): rows sharing a stamp
        // and source come from one report.
        var sizes = new Dictionary<(long, int), int>();
        if (rows.Count > 0)
        {
            await using var sizeCommand = Create(db, null, """
                WITH s(st) AS (SELECT DISTINCT value FROM json_each($stamps))
                SELECT Stamp, Source, COUNT(DISTINCT Ch) FROM (
                    SELECT Stamp, Source, CharacterA AS Ch FROM HostileCoSighting WHERE Stamp IN s
                    UNION ALL
                    SELECT Stamp, Source, CharacterB FROM HostileCoSighting WHERE Stamp IN s)
                GROUP BY Stamp, Source
                """, ("$stamps", JsonSerializer.Serialize(rows.Select(r => r.Stamp).Distinct().ToArray(), CoreJson.Default.Int64Array)));
            await using var reader = await sizeCommand.ExecuteReaderAsync(cancellationToken);
            while (await reader.ReadAsync(cancellationToken))
            {
                sizes[(reader.GetInt64(0), reader.GetInt32(1))] = reader.GetInt32(2);
            }
        }

        return rows.Select(r => new HostileCoSighting(r.A, r.B, FromStamp(r.Stamp), (HostileSightingSource)r.Source,
            sizes.GetValueOrDefault((r.Stamp, r.Source)))).ToList();
    }

    public Task<IReadOnlyList<HostileSighting>> GetSightingsForCharactersAsync(
        IReadOnlyCollection<long> characterIds, DateTime sinceUtc, int limit, CancellationToken cancellationToken = default) =>
        characterIds.Count == 0
            ? Task.FromResult<IReadOnlyList<HostileSighting>>([])
            : QuerySightingsAsync(
                "WHERE Stamp >= $since AND CharacterId IN (SELECT value FROM json_each($ids)) ORDER BY Stamp DESC LIMIT $limit",
                cancellationToken, ("$since", ToStamp(sinceUtc)), ("$ids", JsonSerializer.Serialize(characterIds.ToArray(), CoreJson.Default.Int64Array)), ("$limit", limit));

    public async Task<int> PruneAsync(DateTime olderThanUtc, CancellationToken cancellationToken = default)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            var removed = await DeleteOlderThanAsync(db, ToStamp(olderThanUtc), cancellationToken);
            await ReclaimSpaceAsync(db, cancellationToken);
            return removed;
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private static async Task<int> DeleteOlderThanAsync(SqliteConnection db, long stamp, CancellationToken cancellationToken)
    {
        await using var command = Create(db, null, """
            DELETE FROM HostileSighting WHERE Stamp < $stamp;
            DELETE FROM HostileCoSighting WHERE Stamp < $stamp;
            DELETE FROM KillmailCache WHERE Stamp < $stamp;
            DELETE FROM KillmailParticipant WHERE Stamp < $stamp;
            DELETE FROM PilotProfileCache WHERE FetchedStamp < $stamp;
            """, ("$stamp", stamp));
        return await command.ExecuteNonQueryAsync(cancellationToken);
    }

    /// <summary>
    /// Hands freed pages back to the file system (when the database uses incremental auto-vacuum) and cuts the WAL
    /// back down. Best effort: a busy reader just means it happens next time.
    /// </summary>
    internal static async Task ReclaimSpaceAsync(SqliteConnection db, CancellationToken cancellationToken)
    {
        foreach (var pragma in new[] { "PRAGMA incremental_vacuum;", "PRAGMA wal_checkpoint(TRUNCATE);" })
        {
            try
            {
                await using var command = db.CreateCommand();
                command.CommandText = pragma;
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                while (await reader.ReadAsync(cancellationToken)) { }
            }
            catch (SqliteException)
            {
            }
        }
    }

    /// <summary>
    /// One-time and startup clean-up, run before anything else opens the database: drops rows past the retention
    /// window and rebuilds the co-sighting table without its hidden rowid (keeping only rows still inside the window,
    /// which is much faster than deleting millions of old ones).
    /// </summary>
    internal static async Task CompactAsync(SqliteConnection db, DateTime olderThanUtc, CancellationToken cancellationToken)
    {
        if (!await TableExistsAsync(db, "HostileCoSighting", cancellationToken)) return;
        var stamp = ToStamp(olderThanUtc);
        await using (var sql = db.CreateCommand())
        {
            sql.CommandText = "SELECT sql FROM sqlite_master WHERE type = 'table' AND name = 'HostileCoSighting'";
            var definition = await sql.ExecuteScalarAsync(cancellationToken) as string ?? string.Empty;
            if (!definition.Contains("WITHOUT ROWID", StringComparison.OrdinalIgnoreCase))
            {
                await using var transaction = (SqliteTransaction)await db.BeginTransactionAsync(cancellationToken);
                await using var rebuild = Create(db, transaction, """
                    DROP TABLE IF EXISTS HostileCoSighting_Old;
                    ALTER TABLE HostileCoSighting RENAME TO HostileCoSighting_Old;
                    DROP INDEX IF EXISTS IX_HostileCoSighting_B;
                    DROP INDEX IF EXISTS IX_HostileCoSighting_Stamp;
                    """ + CoSightingTable + """
                    INSERT OR IGNORE INTO HostileCoSighting (CharacterA, CharacterB, Stamp, Source)
                        SELECT CharacterA, CharacterB, Stamp, Source FROM HostileCoSighting_Old WHERE Stamp >= $stamp;
                    DROP TABLE HostileCoSighting_Old;
                    """, ("$stamp", stamp));
                await rebuild.ExecuteNonQueryAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            }
        }

        if (await TableExistsAsync(db, "KillmailParticipant", cancellationToken)
            && await TableExistsAsync(db, "KillmailCache", cancellationToken)
            && await TableExistsAsync(db, "PilotProfileCache", cancellationToken)
            && await TableExistsAsync(db, "HostileSighting", cancellationToken))
        {
            await DeleteOlderThanAsync(db, stamp, cancellationToken);
        }
    }

    private static async Task<bool> TableExistsAsync(SqliteConnection db, string table, CancellationToken cancellationToken)
    {
        await using var command = Create(db, null, "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name", ("$name", table));
        return Convert.ToInt64(await command.ExecuteScalarAsync(cancellationToken)) > 0;
    }

    public async Task AddParticipantsAsync(IReadOnlyList<KillmailParticipant> participants, CancellationToken cancellationToken = default)
    {
        if (participants.Count == 0) return;
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            await using var transaction = (SqliteTransaction)await db.BeginTransactionAsync(cancellationToken);
            foreach (var p in participants)
            {
                await using var insert = Create(db, transaction, """
                    INSERT OR IGNORE INTO KillmailParticipant
                        (KillmailId, CharacterId, Name, CorporationId, AllianceId, ShipTypeId, IsVictim, SystemId, Stamp)
                    VALUES ($km, $cid, $name, $corp, $alliance, $ship, $victim, $sys, $stamp)
                    """,
                    ("$km", p.KillmailId), ("$cid", p.CharacterId), ("$name", p.Name), ("$corp", p.CorporationId),
                    ("$alliance", p.AllianceId), ("$ship", p.ShipTypeId), ("$victim", p.IsVictim ? 1 : 0),
                    ("$sys", p.SystemId), ("$stamp", ToStamp(p.TimestampUtc)));
                await insert.ExecuteNonQueryAsync(cancellationToken);
            }

            await transaction.CommitAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    public async Task<IReadOnlyList<KillmailParticipant>> GetParticipantsSinceAsync(DateTime sinceUtc, int limit,
        CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var command = Create(db, null, """
            SELECT KillmailId, CharacterId, Name, CorporationId, AllianceId, ShipTypeId, IsVictim, SystemId, Stamp
            FROM KillmailParticipant WHERE Stamp >= $since ORDER BY Stamp DESC LIMIT $limit
            """, ("$since", ToStamp(sinceUtc)), ("$limit", limit));
        var result = new List<KillmailParticipant>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new KillmailParticipant(reader.GetInt64(0), reader.GetInt64(1), reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetInt64(3), reader.IsDBNull(4) ? null : reader.GetInt64(4),
                reader.IsDBNull(5) ? null : reader.GetInt32(5), reader.GetInt64(6) != 0, reader.GetInt64(7), FromStamp(reader.GetInt64(8))));
        }

        return result;
    }

    public async Task<PilotThreatProfile?> GetProfileAsync(long characterId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var command = Create(db, null, "SELECT Value FROM PilotProfileCache WHERE CharacterId = $cid", ("$cid", characterId));
        if (await command.ExecuteScalarAsync(cancellationToken) is not string json) return null;
        try
        {
            return JsonSerializer.Deserialize(json, CoreJson.Default.PilotThreatProfile);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task SaveProfileAsync(PilotThreatProfile profile, CancellationToken cancellationToken = default)
    {
        var json = JsonSerializer.Serialize(profile, CoreJson.Default.PilotThreatProfile);
        await ExecuteWriteAsync("""
            INSERT INTO PilotProfileCache (CharacterId, Value, FetchedStamp) VALUES ($cid, $value, $stamp)
            ON CONFLICT(CharacterId) DO UPDATE SET Value = excluded.Value, FetchedStamp = excluded.FetchedStamp
            """, cancellationToken, ("$cid", profile.CharacterId), ("$value", json), ("$stamp", ToStamp(profile.StatsFetchedUtc)));
    }

    public async Task<string?> GetKillmailJsonAsync(long killmailId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var command = Create(db, null, "SELECT Value FROM KillmailCache WHERE KillmailId = $id", ("$id", killmailId));
        return await command.ExecuteScalarAsync(cancellationToken) switch
        {
            byte[] compressed => Decompress(compressed),
            string json => json, // stored before compression; ages out with the retention window
            _ => null
        };
    }

    /// <summary>Killmails are stored Brotli-compressed: the raw ESI JSON is several times bigger and read rarely.</summary>
    public Task SaveKillmailJsonAsync(long killmailId, string hash, string json, CancellationToken cancellationToken = default) =>
        ExecuteWriteAsync("""
            INSERT OR REPLACE INTO KillmailCache (KillmailId, Hash, Value, Stamp) VALUES ($id, $hash, $value, $stamp)
            """, cancellationToken, ("$id", killmailId), ("$hash", hash), ("$value", Compress(json)), ("$stamp", ToStamp(DateTime.UtcNow)));

    internal static byte[] Compress(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        using var output = new MemoryStream(bytes.Length / 3 + 64);
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(bytes);
        }

        return output.ToArray();
    }

    internal static string? Decompress(byte[] data)
    {
        try
        {
            using var input = new MemoryStream(data);
            using var brotli = new BrotliStream(input, CompressionMode.Decompress);
            using var reader = new StreamReader(brotli, Encoding.UTF8);
            return reader.ReadToEnd();
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    public async Task<int?> GetTypeGroupAsync(int typeId, CancellationToken cancellationToken = default)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var command = Create(db, null, "SELECT GroupId FROM TypeGroupCache WHERE TypeId = $id", ("$id", typeId));
        return await command.ExecuteScalarAsync(cancellationToken) is long value ? (int)value : null;
    }

    public Task SaveTypeGroupAsync(int typeId, int groupId, CancellationToken cancellationToken = default) =>
        ExecuteWriteAsync("INSERT OR REPLACE INTO TypeGroupCache (TypeId, GroupId) VALUES ($id, $group)",
            cancellationToken, ("$id", typeId), ("$group", groupId));

    private async Task<IReadOnlyList<HostileSighting>> QuerySightingsAsync(
        string whereOrderLimit, CancellationToken cancellationToken, params (string Key, object? Value)[] args)
    {
        await using var db = await OpenAsync(cancellationToken);
        await using var command = Create(db, null, $"""
            SELECT CharacterId, Name, SystemId, SystemName, Stamp, Source, ReportKey, ShipTypeId, ReportedCount, KillmailId, IsVictim, Reporter, KillmailRole, AlliedCount
            FROM HostileSighting {whereOrderLimit}
            """, args);
        var result = new List<HostileSighting>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            result.Add(new HostileSighting
            {
                CharacterId = reader.IsDBNull(0) ? null : reader.GetInt64(0),
                Name = reader.GetString(1),
                SystemId = reader.GetInt64(2),
                SystemName = reader.GetString(3),
                TimestampUtc = FromStamp(reader.GetInt64(4)),
                Source = (HostileSightingSource)reader.GetInt32(5),
                ReportKey = reader.GetString(6),
                ShipTypeId = reader.IsDBNull(7) ? null : reader.GetInt32(7),
                ReportedCount = reader.GetInt32(8),
                KillmailId = reader.IsDBNull(9) ? null : reader.GetInt64(9),
                IsVictim = reader.GetInt32(10) != 0,
                Reporter = reader.IsDBNull(11) ? null : reader.GetString(11),
                KillmailRole = reader.IsDBNull(12) ? null : reader.GetString(12),
                AlliedCount = reader.IsDBNull(13) ? null : reader.GetInt32(13)
            });
        }

        return result;
    }

    private async Task ExecuteWriteAsync(string sql, CancellationToken cancellationToken, params (string Key, object? Value)[] args)
    {
        await _writeGate.WaitAsync(cancellationToken);
        try
        {
            await using var db = await OpenAsync(cancellationToken);
            await using var command = Create(db, null, sql, args);
            await command.ExecuteNonQueryAsync(cancellationToken);
        }
        finally
        {
            _writeGate.Release();
        }
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken cancellationToken)
    {
        var db = new SqliteConnection(connectionString);
        await db.OpenAsync(cancellationToken);
        await using var pragma = db.CreateCommand();
        pragma.CommandText = $"PRAGMA busy_timeout = 5000; PRAGMA journal_size_limit = {JournalSizeLimitBytes};";
        await pragma.ExecuteNonQueryAsync(cancellationToken);
        return db;
    }

    private static SqliteCommand Create(SqliteConnection db, SqliteTransaction? transaction, string sql,
        params (string Key, object? Value)[] args)
    {
        var command = db.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (key, value) in args)
        {
            command.Parameters.AddWithValue(key, value ?? DBNull.Value);
        }

        return command;
    }

    internal static long ToStamp(DateTime utc) =>
        new DateTimeOffset(DateTime.SpecifyKind(utc, DateTimeKind.Utc)).ToUnixTimeMilliseconds();

    internal static DateTime FromStamp(long stamp) => DateTimeOffset.FromUnixTimeMilliseconds(stamp).UtcDateTime;

    public void Dispose() => _writeGate.Dispose();
}
