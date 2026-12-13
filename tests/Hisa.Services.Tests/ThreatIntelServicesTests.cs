using System.Net;
using System.Text;
using System.Text.Json;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;
using Hisa.Data.Database;
using Hisa.Esi.Clients;
using Hisa.Services.ThreatIntel;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.Services.Tests;

public sealed class ZkillParsingTests
{
    [Fact]
    public void ParseStats_ReadsCountsTopListsAndActivity()
    {
        const string json = """
            {
              "shipsDestroyed": 120, "shipsLost": 30, "soloKills": 40, "soloLosses": 5,
              "dangerRatio": 80, "gangRatio": 66, "iskDestroyed": 1.5e10,
              "activepvp": { "kills": { "type": "Total Kills", "count": 7 } },
              "months": { "202612": { "shipsDestroyed": 9 }, "202611": { "shipsDestroyed": 4 }, "202501": { "shipsDestroyed": 100 } },
              "topLists": [
                { "type": "shipType", "values": [ { "kills": 30, "shipTypeID": 11963, "shipName": "Rapier" } ] },
                { "type": "solarSystem", "values": [ { "kills": 12, "solarSystemID": 30004759, "solarSystemName": "1DQ1-A" } ] }
              ],
              "activity": { "max": 5, "0": { "20": 3, "21": 1 }, "3": { "20": 2 }, "days": ["Sun"] }
            }
            """;
        using var document = JsonDocument.Parse(json);

        var stats = ZkillParsing.ParseStats(document.RootElement, new DateTime(2026, 12, 3, 0, 0, 0, DateTimeKind.Utc))!;

        Assert.Equal(120, stats.ShipsDestroyed);
        Assert.Equal(7, stats.ActivePvpKills);
        Assert.Equal(13, stats.KillsLast90Days);
        Assert.Equal("Rapier", Assert.Single(stats.TopShips).Name);
        Assert.Equal(30004759, Assert.Single(stats.TopSystems).Id);
        Assert.Equal(5, stats.ActivityByHour[20]);
        Assert.Equal(1, stats.ActivityByHour[21]);
    }

    [Fact]
    public void ParseKillmailRefs_ReadsHashAndLabels()
    {
        using var document = JsonDocument.Parse("""
            [ { "killmail_id": 5, "zkb": { "hash": "abc", "solo": true, "totalValue": 1000000, "labels": ["solo", "#:1", "loc:nullsec"] } },
              { "killmail_id": 6, "zkb": { } } ]
            """);

        var refs = ZkillParsing.ParseKillmailRefs(document.RootElement, losses: true);

        var single = Assert.Single(refs);
        Assert.Equal("abc", single.Hash);
        Assert.True(single.IsLoss);
        Assert.True(single.Solo);
        Assert.Contains("loc:nullsec", single.Labels);
    }

    [Fact]
    public void Summarize_LossWithCovertCyno_FlagsCyno()
    {
        const string json = """
            { "killmail_id": 10, "killmail_time": "2026-12-01T20:00:00Z", "solar_system_id": 30000142,
              "victim": { "character_id": 7, "ship_type_id": 11963,
                "items": [ { "item_type_id": 28646, "flag": 27 }, { "item_type_id": 2048, "flag": 5 } ] },
              "attackers": [ { "character_id": 8, "ship_type_id": 22456 }, { "character_id": 9, "ship_type_id": 22456 } ] }
            """;

        var summary = ZkillParsing.Summarize(json, 7, t => t == 22456 ? EveShipGroups.BlackOps : t == 11963 ? EveShipGroups.ForceRecon : null,
            t => ZkillParsing.KnownModuleGroups.TryGetValue(t, out var g) ? g : null)!;

        Assert.True(summary.IsLoss);
        Assert.True(summary.VictimFitCyno);
        Assert.True(summary.VictimFitCovertCyno);
        Assert.Equal(EveShipGroups.ForceRecon, summary.PilotShipGroupId);
        Assert.Equal(2, summary.AttackerCount);
        Assert.Empty(summary.OtherAttackerCharacterIds);
    }

    [Fact]
    public void Summarize_Kill_RecordsCompanionsAndTheirHulls()
    {
        const string json = """
            { "killmail_id": 11, "killmail_time": "2026-12-01T20:00:00Z", "solar_system_id": 30000142,
              "victim": { "character_id": 1, "ship_type_id": 670 },
              "attackers": [ { "character_id": 7, "ship_type_id": 11963 }, { "character_id": 8, "ship_type_id": 22456 } ] }
            """;

        var summary = ZkillParsing.Summarize(json, 7, t => t == 22456 ? EveShipGroups.BlackOps : t == 11963 ? EveShipGroups.ForceRecon : null, _ => null)!;

        Assert.False(summary.IsLoss);
        Assert.Equal(11963, summary.PilotShipTypeId);
        Assert.Equal([8L], summary.OtherAttackerCharacterIds);
        Assert.Equal([EveShipGroups.BlackOps], summary.AttackerShipGroupIds);
    }

    [Fact]
    public void Summarize_CountsDropBlackOpsAndCapitals_IgnoringTheMarshal_AndFlagsStructures()
    {
        const string json = """
            { "killmail_id": 12, "killmail_time": "2026-12-01T20:00:00Z", "solar_system_id": 30000142,
              "victim": { "corporation_id": 1, "ship_type_id": 35832 },
              "attackers": [ { "character_id": 7, "ship_type_id": 12011 }, { "character_id": 8, "ship_type_id": 22456 },
                             { "character_id": 9, "ship_type_id": 44996 }, { "character_id": 10, "ship_type_id": 37604 } ] }
            """;
        int? Group(int t) => t switch
        {
            22456 or 44996 => EveShipGroups.BlackOps, 37604 => EveShipGroups.ForceAuxiliary, 35832 => 1657, 12011 => EveShipGroups.HeavyAssaultCruiser, _ => null
        };

        var summary = ZkillParsing.Summarize(json, 7, Group, _ => null)!;

        Assert.Equal(1, summary.BlackOpsAttackers); // the Sin, not the Marshal
        Assert.Equal(1, summary.CapitalAttackers);
        Assert.True(summary.VictimIsStructure);
    }
}

public sealed class ThreatIntelStoreTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"hisa-threat-{Guid.NewGuid():N}.db");
    private string ConnectionString => new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();

    [Fact]
    public async Task Sightings_RoundTripDeduplicateAndPrune()
    {
        using var store = new ThreatIntelStore(ConnectionString);
        await store.InitializeAsync();
        var now = DateTime.UtcNow;
        HostileSighting Make(string key, DateTime at) => new()
        {
            CharacterId = 7, Name = "Pilot A", SystemId = 30000142, SystemName = "Jita", TimestampUtc = at,
            Source = HostileSightingSource.Intel, ReportKey = key, ReportedCount = 4
        };

        await store.AddSightingsAsync([Make("r1", now), Make("r1", now), Make("old", now.AddDays(-40))],
            [new HostileCoSighting(8, 7, now, HostileSightingSource.Intel), new HostileCoSighting(7, 9, now, HostileSightingSource.Killmail)]);

        var recent = await store.GetCharacterSightingsAsync(7, 10);
        Assert.Equal(2, recent.Count);
        Assert.Equal("r1", recent[0].ReportKey);
        Assert.Equal(4, recent[0].ReportedCount);

        var companions = await store.GetCompanionsAsync(7, now.AddDays(-1), 10);
        Assert.Equal([8L, 9L], companions.Select(c => c.CharacterId).Order().ToArray());

        await store.PruneAsync(now.AddDays(-30));
        Assert.Single(await store.GetCharacterSightingsAsync(7, 10));
    }

    [Fact]
    public async Task Profiles_KillmailsAndTypeGroups_RoundTrip()
    {
        using var store = new ThreatIntelStore(ConnectionString);
        await store.InitializeAsync();
        var profile = new PilotThreatProfile
        {
            CharacterId = 7, Name = "Pilot A", Score = 81, Level = ThreatLevel.Critical,
            Archetypes = ThreatArchetype.HotDropper | ThreatArchetype.BlackOps,
            TopShips = [new ZkillTopEntry(22456, "Sin", 40)], Reasons = ["+30 Hot dropper profile"],
            StatsFetchedUtc = DateTime.UtcNow, Stats = new ZkillCharacterStats { ShipsDestroyed = 10, ActivityByHour = new int[24] }
        };

        await store.SaveProfileAsync(profile);
        await store.SaveKillmailJsonAsync(55, "h", "{}");
        await store.SaveTypeGroupAsync(28646, 658);

        var loaded = await store.GetProfileAsync(7);
        Assert.NotNull(loaded);
        Assert.Equal(81, loaded!.Score);
        Assert.Equal(ThreatArchetype.HotDropper | ThreatArchetype.BlackOps, loaded.Archetypes);
        Assert.Equal("Sin", Assert.Single(loaded.TopShips).Name);
        Assert.Equal(10, loaded.Stats!.ShipsDestroyed);
        Assert.Equal("{}", await store.GetKillmailJsonAsync(55));
        Assert.Equal(658, await store.GetTypeGroupAsync(28646));
        Assert.Null(await store.GetTypeGroupAsync(1));
    }

    [Fact]
    public async Task KillmailCache_StoresCompressedAndStillReadsOldTextRows()
    {
        using var store = new ThreatIntelStore(ConnectionString);
        await store.InitializeAsync();
        var json = "{\"killmail_id\":1,\"attackers\":[" + string.Join(",", Enumerable.Range(0, 50).Select(i => $"{{\"character_id\":{i},\"ship_type_id\":22456}}")) + "]}";
        await store.SaveKillmailJsonAsync(1, "h", json);
        await using (var db = new SqliteConnection(ConnectionString))
        {
            await db.OpenAsync();
            await using var command = db.CreateCommand();
            command.CommandText = """
                SELECT typeof(Value), length(Value) FROM KillmailCache WHERE KillmailId = 1;
                """;
            await using var reader = await command.ExecuteReaderAsync();
            Assert.True(await reader.ReadAsync());
            Assert.Equal("blob", reader.GetString(0));
            Assert.True(reader.GetInt64(1) < json.Length / 3);
            await reader.DisposeAsync();
            await using var legacy = db.CreateCommand();
            legacy.CommandText = "INSERT INTO KillmailCache (KillmailId, Hash, Value, Stamp) VALUES (2, 'h', '{\"old\":true}', 0)";
            await legacy.ExecuteNonQueryAsync();
        }

        Assert.Equal(json, await store.GetKillmailJsonAsync(1));
        Assert.Equal("{\"old\":true}", await store.GetKillmailJsonAsync(2));
    }

    [Fact]
    public async Task Maintenance_TrimsOldRowsRebuildsPairTableAndMovesTheOldRetentionDefault()
    {
        var now = DateTime.UtcNow;
        static long Stamp(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();
        await using (var db = new SqliteConnection(ConnectionString))
        {
            await db.OpenAsync();
            await using var setup = db.CreateCommand();
            // A database from before: the pair table with its hidden rowid, 30 days kept, the old default saved.
            setup.CommandText = $"""
                PRAGMA journal_mode = WAL;
                CREATE TABLE Settings (Key TEXT NOT NULL PRIMARY KEY, Value TEXT NOT NULL);
                INSERT INTO Settings VALUES ('ThreatIntel.RetentionDays', '30');
                CREATE TABLE HostileCoSighting (CharacterA INTEGER NOT NULL, CharacterB INTEGER NOT NULL, Stamp INTEGER NOT NULL,
                    Source INTEGER NOT NULL, PRIMARY KEY (CharacterA, CharacterB, Stamp));
                CREATE INDEX IX_HostileCoSighting_B ON HostileCoSighting(CharacterB, Stamp);
                CREATE INDEX IX_HostileCoSighting_Stamp ON HostileCoSighting(Stamp);
                INSERT INTO HostileCoSighting VALUES (7, 8, {Stamp(now.AddHours(-3))}, 1), (7, 9, {Stamp(now.AddDays(-10))}, 1);
                """;
            await setup.ExecuteNonQueryAsync();
        }

        using (var store = new ThreatIntelStore(ConnectionString))
        {
            await store.InitializeAsync();
            await store.SaveKillmailJsonAsync(1, "h", "{}");
        }

        await using (var db = new SqliteConnection(ConnectionString))
        {
            await db.OpenAsync();
            await using var old = db.CreateCommand();
            old.CommandText = $"INSERT INTO KillmailCache (KillmailId, Hash, Value, Stamp) VALUES (2, 'h', '{{}}', {Stamp(now.AddDays(-10))})";
            await old.ExecuteNonQueryAsync();
        }

        var initializer = new SqliteDatabaseInitializer(ConnectionString);
        Assert.NotNull(await initializer.MaintainAsync());
        Assert.Null(await initializer.MaintainAsync()); // already compact: nothing big the second time

        await using (var db = new SqliteConnection(ConnectionString))
        {
            await db.OpenAsync();
            async Task<object?> Scalar(string sql)
            {
                await using var command = db.CreateCommand();
                command.CommandText = sql;
                return await command.ExecuteScalarAsync();
            }

            Assert.Contains("WITHOUT ROWID", (string)(await Scalar("SELECT sql FROM sqlite_master WHERE name = 'HostileCoSighting'"))!);
            Assert.Equal(1L, await Scalar("SELECT COUNT(*) FROM HostileCoSighting"));
            Assert.Equal(1L, await Scalar("SELECT COUNT(*) FROM KillmailCache"));
            Assert.Equal("2", await Scalar("SELECT Value FROM Settings WHERE Key = 'ThreatIntel.RetentionDays'"));
            Assert.Equal(2L, await Scalar("PRAGMA auto_vacuum"));
            Assert.Equal(2L, await Scalar("SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name LIKE 'IX_HostileCoSighting_%'"));
        }

        using var reopened = new ThreatIntelStore(ConnectionString);
        await reopened.InitializeAsync();
        Assert.Equal([8L], (await reopened.GetCompanionsAsync(7, now.AddDays(-1), 10)).Select(c => c.CharacterId));
    }

    [Fact]
    public async Task Maintenance_KeepsARetentionTheUserChose()
    {
        await using (var db = new SqliteConnection(ConnectionString))
        {
            await db.OpenAsync();
            await using var setup = db.CreateCommand();
            setup.CommandText = """
                CREATE TABLE Settings (Key TEXT NOT NULL PRIMARY KEY, Value TEXT NOT NULL);
                INSERT INTO Settings VALUES ('ThreatIntel.RetentionDays', '7');
                """;
            await setup.ExecuteNonQueryAsync();
        }

        await new SqliteDatabaseInitializer(ConnectionString).MaintainAsync();

        await using var check = new SqliteConnection(ConnectionString);
        await check.OpenAsync();
        await using var command = check.CreateCommand();
        command.CommandText = "SELECT Value FROM Settings WHERE Key = 'ThreatIntel.RetentionDays'";
        Assert.Equal("7", await command.ExecuteScalarAsync());
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch (IOException) { }
    }
}

public sealed class HostileTrackerServiceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"hisa-tracker-{Guid.NewGuid():N}.db");
    private readonly ThreatIntelStore _store;
    private readonly FakeProfiles _profiles = new();
    private readonly HostileTrackerService _tracker;

    public HostileTrackerServiceTests()
    {
        var connection = new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString();
        _store = new ThreatIntelStore(connection);
        _store.InitializeAsync().GetAwaiter().GetResult();
        _tracker = new HostileTrackerService(new FakeIntelFeed(), _profiles, _store, null!, new FakeNamesClient(),
            new FakeSettings(), NullLogger<HostileTrackerService>.Instance);
        _tracker.SetSystemIdsForTests(new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["Jita"] = 30000142, ["Perimeter"] = 30000144 });
    }

    private static IntelChatReport Intel(string key, params (string Name, long Id)[] pilots) => IntelAt(key, 0, pilots);

    private static IntelChatReport IntelAt(string key, double minutesAgo, params (string Name, long Id)[] pilots) => new()
    {
        DedupeKey = key, TimestampUtc = DateTime.UtcNow.AddMinutes(-minutesAgo), ChannelName = "intel", ReporterName = "scout", MessageText = "x",
        SourceFilePath = "f", Systems = ["Jita"], ShipClasses = [], ReportedShipNames = [], ReportedShipTypeIds = [], Alerts = [],
        ReportedHostileNames = pilots.Select(p => p.Name).ToList(),
        ReportedHostileCharacterIds = pilots.ToDictionary(p => p.Name, p => p.Id, StringComparer.OrdinalIgnoreCase),
        ReportedHostileCount = pilots.Length + 3
    };

    [Fact]
    public async Task IntelReport_RecordsSightingsCoSightingsAndRequestsProfiles()
    {
        await _tracker.RecordAsync(Intel("r1", ("Pilot A", 7), ("Pilot B", 8)), CancellationToken.None);

        var active = _tracker.GetActiveHostiles(TimeSpan.FromHours(1));
        Assert.Equal(2, active.Count);
        Assert.All(active, h => Assert.Equal(5, h.LastSighting.ReportedCount));
        Assert.Equal(new long[] { 7, 8 }, _profiles.Requested.Order().ToArray());
        Assert.Equal([8L], (await _store.GetCompanionsAsync(7, DateTime.UtcNow.AddDays(-1), 5)).Select(c => c.CharacterId));
    }

    [Fact]
    public async Task Killmail_WithTrackedAttacker_RecordsOnlyTrackedAndKeyPilots()
    {
        await _tracker.RecordAsync(Intel("r1", ("Pilot A", 7)), CancellationToken.None);
        var killmail = new IntelChatReport
        {
            DedupeKey = "km", TimestampUtc = DateTime.UtcNow, ChannelName = "zKillboard", ReporterName = "zKillboard",
            MessageText = "Killmail", SourceFilePath = "api://zkillboard/r2z2", Systems = ["Perimeter"], ShipClasses = [],
            ReportedShipNames = [], ReportedShipTypeIds = [], Alerts = [], ReportedHostileNames = [],
            Killmail = new IntelKillmailDetails
            {
                KillmailId = 99, VictimCharacterId = 1,
                Attackers = Enumerable.Range(0, 10).Select(i => new IntelKillmailAttacker
                {
                    CharacterId = i == 0 ? 7 : 100 + i, FinalBlow = i == 3, DamageDone = i == 5 ? 9000 : 10
                }).ToList()
            }
        };

        await _tracker.RecordAsync(killmail, CancellationToken.None);

        var pilotA = _tracker.GetHostile("Pilot A")!;
        Assert.Equal("Perimeter", pilotA.LastSighting.SystemName);
        Assert.Equal(10, pilotA.LastSighting.ReportedCount);
        Assert.Equal(9, (await _store.GetCompanionsAsync(7, DateTime.UtcNow.AddDays(-1), 20)).Count);

        // Pilot A plus the final blow (103) and the top damage dealer (105); the other 7 are just the headcount.
        var active = _tracker.GetActiveHostiles(TimeSpan.FromHours(1));
        Assert.Equal(3, active.Count);
        Assert.Equal("final blow", active.Single(h => h.CharacterId == 103).LastSighting.KillmailRole);
        Assert.Equal("top damage", active.Single(h => h.CharacterId == 105).LastSighting.KillmailRole);
        Assert.All(active, h => Assert.Equal(10, h.LastSighting.ReportedCount));
    }

    [Fact]
    public async Task Killmail_LinkedOnlyThroughKillmailPilot_DoesNotSnowball()
    {
        await Killmail_WithTrackedAttacker_RecordsOnlyTrackedAndKeyPilots();
        // 103 came in from a killmail. A later mail with 103 still updates 103, but its key pilots are capped at 4.
        await _tracker.RecordAsync(KillmailWith(2, Enumerable.Range(0, 40).Select(i => new IntelKillmailAttacker
        {
            CharacterId = i == 0 ? 103 : 300 + i, DamageDone = 40 - i, FinalBlow = i == 1
        }).ToArray()), CancellationToken.None);

        Assert.True(_tracker.GetActiveHostiles(TimeSpan.FromHours(1)).Count <= 3 + KillmailRelevance.MaxPicks);
    }

    [Fact]
    public async Task WarmUp_SkipsPilotsOnlySeenAsAnonymousKillmailAttackers()
    {
        var now = DateTime.UtcNow;
        HostileSighting S(long id, string name, HostileSightingSource source, string? role = null) => new()
        {
            CharacterId = id, Name = name, SystemId = 30000142, SystemName = "Jita", TimestampUtc = now, Source = source,
            ReportKey = $"k{id}", ReportedCount = 20, KillmailRole = role
        };
        await _store.AddSightingsAsync([S(1, "Old Spam", HostileSightingSource.Killmail), S(2, "Intel Guy", HostileSightingSource.Intel),
            S(3, "Key Pilot", HostileSightingSource.Killmail, "final blow")], []);

        await _tracker.WarmFromStoreAsync(CancellationToken.None);

        Assert.Null(_tracker.GetHostile("Old Spam"));
        Assert.NotNull(_tracker.GetHostile("Intel Guy"));
        Assert.Equal("final blow", _tracker.GetHostile("Key Pilot")?.LastSighting.KillmailRole);
    }

    [Fact]
    public async Task Groups_SharedKillmail_FormsGroupSizedFromAttackers()
    {
        _tracker.SetJumpGraphForTests(new JumpGraph([(30000142, 30000144)]));
        await Killmail_WithTrackedAttacker_RecordsOnlyTrackedAndKeyPilots();
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        var group = Assert.Single(_tracker.GetGroups());
        Assert.Equal(7, group.Key);
        Assert.Equal(3, group.AllMembers.Count);
        Assert.Equal(10, group.EstimatedSize);
        Assert.Equal(10, group.ActiveSize);
        Assert.EndsWith("+9", group.Name);
        Assert.Equal(7, _tracker.GetHostile("Pilot A")!.GroupKey);

        // Pilot A moved Jita → Perimeter (1 jump).
        var leg = Assert.Single(group.Movement.Legs);
        Assert.Equal(1, leg.Jumps);
        Assert.Equal(new long[] { 30000142, 30000144 }, group.Trail.Select(t => t.SystemId).Distinct().ToArray());
    }

    [Fact]
    public async Task Store_CoSightingsAmongAndSightingsForCharacters_FilterByIds()
    {
        await _tracker.RecordAsync(Intel("r1", ("Pilot A", 7), ("Pilot B", 8), ("Pilot C", 9)), CancellationToken.None);
        var since = DateTime.UtcNow.AddDays(-1);

        var among = await _store.GetCoSightingsAmongAsync([7, 8], since);
        var pair = Assert.Single(among);
        Assert.Equal((7L, 8L), (Math.Min(pair.CharacterA, pair.CharacterB), Math.Max(pair.CharacterA, pair.CharacterB)));

        var sightings = await _store.GetSightingsForCharactersAsync([9], since, 10);
        Assert.Equal("Pilot C", Assert.Single(sightings).Name);
    }

    [Fact]
    public async Task Killmail_WithoutTrackedPilots_IsIgnored()
    {
        var killmail = new IntelChatReport
        {
            DedupeKey = "km", TimestampUtc = DateTime.UtcNow, ChannelName = "zKillboard", ReporterName = "zKillboard",
            MessageText = "Killmail", SourceFilePath = "z", Systems = ["Jita"], ShipClasses = [], ReportedShipNames = [],
            ReportedShipTypeIds = [], Alerts = [], ReportedHostileNames = [],
            Killmail = new IntelKillmailDetails { KillmailId = 1, Attackers = [new IntelKillmailAttacker { CharacterId = 500 }] }
        };

        await _tracker.RecordAsync(killmail, CancellationToken.None);

        Assert.Empty(_tracker.GetActiveHostiles(TimeSpan.FromHours(1)));
    }

    private sealed class MovableClock(DateTime nowUtc) : TimeProvider
    {
        public DateTime Now { get; set; } = nowUtc;
        public override DateTimeOffset GetUtcNow() => new(Now, TimeSpan.Zero);
    }

    [Fact]
    public async Task Housekeeping_ExpiresKillmailsAndForgetsNamesAfterTwoDays()
    {
        var clock = new MovableClock(DateTime.UtcNow);
        var tracker = new HostileTrackerService(new FakeIntelFeed(), _profiles, _store, null!, new FakeNamesClient(),
            new FakeSettings(), NullLogger<HostileTrackerService>.Instance, clock: clock);
        tracker.SetSystemIdsForTests(new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["Jita"] = 30000142 });
        await tracker.RecordAsync(Intel("r1", ("Pilot A", 7)), CancellationToken.None);
        await tracker.RecordAsync(KillmailWith(5, new IntelKillmailAttacker { CharacterId = 7, Name = "Pilot A", DamageDone = 10 },
            new IntelKillmailAttacker { CharacterId = 8, Name = "Pilot B", DamageDone = 20, FinalBlow = true }), CancellationToken.None);
        Assert.Equal(1, tracker.KillmailsInMemory);
        Assert.True(tracker.KnownNameCount >= 1);

        clock.Now = clock.Now.AddDays(1);
        tracker.Housekeep();
        Assert.Equal(1, tracker.KillmailsInMemory); // still inside the window

        clock.Now = clock.Now.AddDays(1.5);
        tracker.Housekeep();
        Assert.Equal(0, tracker.KillmailsInMemory);
        Assert.Equal(0, tracker.KnownNameCount);
    }

    [Fact]
    public void CompactReportKey_ShortensLongIntelKeysOnly()
    {
        Assert.Equal("km:5", HostileTrackerService.CompactReportKey("km:5"));
        var longKey = "intel:2026-12-13T06:00:00.0000000Z:scout:" + new string('x', 200);
        var compact = HostileTrackerService.CompactReportKey(longKey);
        Assert.True(compact.Length < 48);
        Assert.Equal(compact, HostileTrackerService.CompactReportKey(longKey));
        Assert.NotEqual(compact, HostileTrackerService.CompactReportKey(longKey + "y"));
    }

    private static IntelChatReport KillmailWith(long killmailId, params IntelKillmailAttacker[] attackers) => new()
    {
        DedupeKey = $"km{killmailId}", TimestampUtc = DateTime.UtcNow, ChannelName = "zKillboard", ReporterName = "zKillboard",
        MessageText = "Killmail", SourceFilePath = "z", Systems = ["Jita"], ShipClasses = [], ReportedShipNames = [],
        ReportedShipTypeIds = [], Alerts = [], ReportedHostileNames = [],
        Killmail = new IntelKillmailDetails { KillmailId = killmailId, Attackers = [.. attackers] }
    };

    private HostileTrackerService TrackerWith(FakeWatchlist watchlist)
    {
        var tracker = new HostileTrackerService(new FakeIntelFeed(), _profiles, _store, null!, new FakeNamesClient(),
            new FakeSettings(), NullLogger<HostileTrackerService>.Instance, watchlist: watchlist);
        tracker.SetSystemIdsForTests(new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["Jita"] = 30000142 });
        return tracker;
    }

    private async Task<HostileTrackerService> TrackerWithStandings(FakeWatchlist watchlist, long ownAllianceId)
    {
        var standings = new Hisa.Services.Standings.StandingsService(new FakeSettings());
        await standings.SetOwnAllianceAsync(new AllianceInfo { Id = ownAllianceId, Name = "Us" });
        var tracker = new HostileTrackerService(new FakeIntelFeed(), _profiles, _store, null!, new FakeNamesClient(),
            new FakeSettings(), NullLogger<HostileTrackerService>.Instance, watchlist: watchlist, standings: standings);
        tracker.SetSystemIdsForTests(new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase) { ["Jita"] = 30000142 });
        return tracker;
    }

    [Fact]
    public async Task FriendlyKill_IsNeverRecorded_EvenWithWatchlistedAttacker()
    {
        var tracker = await TrackerWithStandings(new FakeWatchlist(new ThreatWatchEntry { Name = "Big FC", CharacterId = 500, Label = "FC" }), 1);

        // Two of three pilots are ours: our kill.
        await tracker.RecordAsync(KillmailWith(10,
            new IntelKillmailAttacker { CharacterId = 500, Name = "Big FC", AllianceId = 2 },
            new IntelKillmailAttacker { CharacterId = 600, Name = "Blue One", AllianceId = 1 },
            new IntelKillmailAttacker { CharacterId = 601, Name = "Blue Two", AllianceId = 1 }), CancellationToken.None);

        Assert.Empty(tracker.GetActiveHostiles(TimeSpan.FromHours(1)));
    }

    [Fact]
    public async Task HostileKill_LeavesFriendlyAttackersOut()
    {
        var tracker = await TrackerWithStandings(new FakeWatchlist(
            new ThreatWatchEntry { Name = "Big FC", CharacterId = 500, Label = "FC" },
            new ThreatWatchEntry { Name = "Blue One", CharacterId = 600, Label = "watched" }), 1);

        await tracker.RecordAsync(KillmailWith(11,
            new IntelKillmailAttacker { CharacterId = 500, Name = "Big FC", AllianceId = 2, FinalBlow = true },
            new IntelKillmailAttacker { CharacterId = 600, Name = "Blue One", AllianceId = 1 },
            new IntelKillmailAttacker { CharacterId = 601, Name = "Red Two", AllianceId = 2 }), CancellationToken.None);

        Assert.NotNull(tracker.GetHostile("Big FC"));
        Assert.Null(tracker.GetHostile("Blue One"));
    }

    [Fact]
    public async Task FriendlyFire_OnAKillOfTheirOwnSide_IsNotRecordedAsFightingWithTheKillers()
    {
        var tracker = TrackerWith(new FakeWatchlist(
            new ThreatWatchEntry { Name = "Killer", CharacterId = 500, Label = "x" },
            new ThreatWatchEntry { Name = "Stray", CharacterId = 700, Label = "x" },
            new ThreatWatchEntry { Name = "Brush", CharacterId = 800, Label = "x" }));
        var report = KillmailWith(20,
            new IntelKillmailAttacker { CharacterId = 500, Name = "Killer", AllianceId = 2, CorporationId = 20, DamageDone = 5000, FinalBlow = true },
            new IntelKillmailAttacker { CharacterId = 501, Name = "Wing", AllianceId = 2, CorporationId = 20, DamageDone = 4000 },
            // The victim's alliance mate, hit by accident.
            new IntelKillmailAttacker { CharacterId = 700, Name = "Stray", AllianceId = 3, CorporationId = 30, DamageDone = 900 },
            // A lone pilot of a third alliance with a sliver of the damage.
            new IntelKillmailAttacker { CharacterId = 800, Name = "Brush", AllianceId = 4, CorporationId = 40, DamageDone = 20 });
        report = new IntelChatReport
        {
            DedupeKey = report.DedupeKey, TimestampUtc = report.TimestampUtc, ChannelName = report.ChannelName, ReporterName = report.ReporterName,
            MessageText = report.MessageText, SourceFilePath = report.SourceFilePath, Systems = report.Systems, ShipClasses = [],
            ReportedShipNames = [], ReportedShipTypeIds = [], Alerts = [], ReportedHostileNames = [],
            Killmail = new IntelKillmailDetails
            {
                KillmailId = 20, VictimCharacterId = 900, VictimAllianceId = 3, VictimCorporationId = 31, Attackers = report.Killmail!.Attackers
            }
        };

        var (sightings, coSightings, participants) = tracker.BuildKillmailSightings(report);

        Assert.Contains(sightings, s => s.Name == "Killer");
        Assert.DoesNotContain(sightings, s => s.Name is "Stray" or "Brush");
        Assert.DoesNotContain(coSightings, c => c.CharacterA is 700 or 800 || c.CharacterB is 700 or 800);
        Assert.DoesNotContain(participants, p => p.CharacterId is 700 or 800);
        Assert.Contains(participants, p => p.CharacterId == 900 && p.IsVictim);
    }

    [Fact]
    public async Task Killmail_WithWatchlistedAttacker_IsRecordedEvenWhenUntracked()
    {
        var tracker = TrackerWith(new FakeWatchlist(new ThreatWatchEntry { Name = "Big FC", CharacterId = 500, Label = "FC" }));
        var raised = new List<TrackedHostile>();
        tracker.SightingRecorded += (_, h) => raised.Add(h);

        await tracker.RecordAsync(KillmailWith(1, new IntelKillmailAttacker { CharacterId = 500, Name = "Big FC" },
            new IntelKillmailAttacker { CharacterId = 501, Name = "Wingman" }), CancellationToken.None);

        var fc = tracker.GetHostile("Big FC");
        Assert.NotNull(fc);
        Assert.Equal("FC", fc.Watch?.Label);
        Assert.Contains(500L, _profiles.Requested);
        Assert.Contains(raised, h => h.Name == "Big FC" && h.Watch is not null);
    }

    [Fact]
    public async Task IgnoredName_IsNeverTracked()
    {
        var tracker = TrackerWith(new FakeWatchlist(new ThreatWatchEntry { Name = "Ready", Mode = ThreatWatchMode.Ignore }));

        await tracker.RecordAsync(Intel("r1", ("Ready", 7), ("Pilot B", 8)), CancellationToken.None);

        Assert.Null(tracker.GetHostile("Ready"));
        Assert.NotNull(tracker.GetHostile("Pilot B"));
    }

    [Fact]
    public async Task Killmail_WithAttackerFromWatchedCorp_IsRecorded_AndFlaggedByCorp()
    {
        var tracker = TrackerWith(new FakeWatchlist(new ThreatWatchEntry
        {
            Name = "Bad Corp", Kind = ThreatWatchKind.Corporation, CorporationId = 9001, Ticker = "BAD"
        }));

        await tracker.RecordAsync(KillmailWith(2, new IntelKillmailAttacker { CharacterId = 700, Name = "Corp Guy", CorporationId = 9001 },
            new IntelKillmailAttacker { CharacterId = 701, Name = "Random", CorporationId = 1234 }), CancellationToken.None);

        Assert.NotNull(tracker.GetHostile("Corp Guy"));
        Assert.Null(tracker.GetHostile("Random"));
    }

    [Fact]
    public async Task WatchedCorpMember_IsStarred_ButNotRaisedToHigh()
    {
        var tracker = TrackerWith(new FakeWatchlist(new ThreatWatchEntry
        {
            Name = "BAD", Kind = ThreatWatchKind.Corporation, CorporationId = 9001, Ticker = "BAD"
        }));
        _profiles.Profiles[7] = new PilotThreatProfile
        {
            CharacterId = 7, Name = "Pilot A", CorporationId = 9001, CapabilityScore = 10, Score = 10, Level = ThreatLevel.Low,
            SchemaVersion = PilotThreatProfile.CurrentSchemaVersion
        };

        await tracker.RecordAsync(Intel("r1", ("Pilot A", 7)), CancellationToken.None);

        var pilot = tracker.GetHostile("Pilot A")!;
        Assert.Equal(ThreatWatchKind.Corporation, pilot.Watch?.Kind);
        Assert.True(pilot.Profile!.Score < 50, $"score {pilot.Profile.Score}");
    }

    [Fact]
    public async Task IgnoredCorpMember_IsHiddenOnceTheirCorpIsKnown()
    {
        var tracker = TrackerWith(new FakeWatchlist(new ThreatWatchEntry
        {
            Name = "Friends", Kind = ThreatWatchKind.Corporation, CorporationId = 4242, Mode = ThreatWatchMode.Ignore
        }));
        _profiles.Profiles[7] = new PilotThreatProfile { CharacterId = 7, Name = "Pilot A", CorporationId = 4242 };

        await tracker.RecordAsync(Intel("r1", ("Pilot A", 7), ("Pilot B", 8)), CancellationToken.None);

        Assert.Null(tracker.GetHostile("Pilot A"));
        Assert.DoesNotContain(tracker.GetActiveHostiles(TimeSpan.FromHours(1)), h => h.Name == "Pilot A");
        Assert.NotNull(tracker.GetHostile("Pilot B"));
    }

    [Fact]
    public async Task Killmail_StoresAlliedCount_AndSizesThePilotByTheirOwnSide()
    {
        await _tracker.RecordAsync(Intel("r1", ("Pilot A", 7)), CancellationToken.None);
        // 25 on the mail, but only 6 share Pilot A's alliance: the rest are a third party.
        await _tracker.RecordAsync(KillmailWith(5, Enumerable.Range(0, 25).Select(i => new IntelKillmailAttacker
        {
            CharacterId = i == 0 ? 7 : 600 + i, CorporationId = 1000 + i, AllianceId = i < 6 ? 99 : 77, DamageDone = 10
        }).ToArray()), CancellationToken.None);

        var pilotA = _tracker.GetHostile("Pilot A")!;
        Assert.Equal(25, pilotA.LastSighting.ReportedCount);
        Assert.Equal(6, pilotA.LastSighting.AlliedCount);
        Assert.Equal(6, pilotA.ObservedGroupSize);
        var stored = await _store.GetCharacterSightingsAsync(7, 10);
        Assert.Contains(stored, s => s.AlliedCount == 6);
    }

    [Fact]
    public async Task GroupMembersBigKillmailElsewhere_DoesNotInflateThisPilotsSize()
    {
        _tracker.SetJumpGraphForTests(new JumpGraph([(30000142, 30000144)]));
        await _tracker.RecordAsync(Intel("r1", ("Pilot A", 7), ("Pilot B", 8)), CancellationToken.None);
        await _tracker.RecordAsync(Intel("r2", ("Pilot A", 7), ("Pilot B", 8)), CancellationToken.None);
        // Pilot B later shows up on a 30-pilot killmail in Perimeter, with no allies of note.
        var km = KillmailWith(6, Enumerable.Range(0, 30).Select(i => new IntelKillmailAttacker
        {
            CharacterId = i == 0 ? 8 : 700 + i, CorporationId = 2000 + i, DamageDone = 10
        }).ToArray());
        await _tracker.RecordAsync(new IntelChatReport
        {
            DedupeKey = km.DedupeKey, TimestampUtc = km.TimestampUtc, ChannelName = km.ChannelName, ReporterName = km.ReporterName,
            MessageText = km.MessageText, SourceFilePath = km.SourceFilePath, Systems = ["Perimeter"], ShipClasses = [],
            ReportedShipNames = [], ReportedShipTypeIds = [], Alerts = [], ReportedHostileNames = [], Killmail = km.Killmail
        }, CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        var pilotA = _tracker.GetHostile("Pilot A")!;
        Assert.True(pilotA.ObservedGroupSize < 10, $"Pilot A sized at {pilotA.ObservedGroupSize}");
    }

    [Fact]
    public async Task AcceptedKillmail_StoresEveryParticipant()
    {
        await Killmail_WithTrackedAttacker_RecordsOnlyTrackedAndKeyPilots();

        var stored = await _store.GetParticipantsSinceAsync(DateTime.UtcNow.AddHours(-1), 100);

        Assert.Equal(11, stored.Count); // 10 attackers + the victim
        Assert.Single(stored, p => p.IsVictim && p.CharacterId == 1);
    }

    [Fact]
    public async Task RosterMemberDying_ShrinksTheGroup_EvenWhenNotTracked()
    {
        await Groups_SharedKillmail_FormsGroupSizedFromAttackers();
        Assert.Equal(10, Assert.Single(_tracker.GetGroups()).Roster!.StrengthNow);

        // 106 was only ever a name on the group's killmail. Their death on a mail with no tracked pilots still counts.
        var death = KillmailWith(30, new IntelKillmailAttacker { CharacterId = 900, CorporationId = 5 });
        await _tracker.RecordAsync(new IntelChatReport
        {
            DedupeKey = death.DedupeKey, TimestampUtc = DateTime.UtcNow.AddMinutes(1), ChannelName = death.ChannelName,
            ReporterName = death.ReporterName, MessageText = death.MessageText, SourceFilePath = death.SourceFilePath,
            Systems = ["Perimeter"], ShipClasses = [], ReportedShipNames = [], ReportedShipTypeIds = [], Alerts = [],
            ReportedHostileNames = [],
            Killmail = new IntelKillmailDetails { KillmailId = 30, VictimCharacterId = 106, Attackers = death.Killmail!.Attackers }
        }, CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        var group = Assert.Single(_tracker.GetGroups());
        Assert.Equal(1, group.Roster!.Lost);
        Assert.Equal(9, group.ActiveSize);
    }

    [Fact]
    public async Task TwoGangsOnOneKillmail_AreNotPairedTogether()
    {
        await _tracker.RecordAsync(Intel("r1", ("Pilot A", 7)), CancellationToken.None);
        await _tracker.RecordAsync(Intel("r2", ("Pilot X", 8)), CancellationToken.None);
        await _tracker.RecordAsync(KillmailWith(40,
            new IntelKillmailAttacker { CharacterId = 7, AllianceId = 1, CorporationId = 10 },
            new IntelKillmailAttacker { CharacterId = 70, AllianceId = 1, CorporationId = 10 },
            new IntelKillmailAttacker { CharacterId = 8, AllianceId = 2, CorporationId = 20 },
            new IntelKillmailAttacker { CharacterId = 80, AllianceId = 2, CorporationId = 20 }), CancellationToken.None);

        var companionsOfA = (await _store.GetCompanionsAsync(7, DateTime.UtcNow.AddDays(-1), 20)).Select(c => c.CharacterId).ToList();

        Assert.Contains(70L, companionsOfA);
        Assert.DoesNotContain(8L, companionsOfA);
        Assert.DoesNotContain(80L, companionsOfA);
    }

    [Fact]
    public async Task Units_ListGroupsAndSoloPilots_EachPilotOnce()
    {
        await Groups_SharedKillmail_FormsGroupSizedFromAttackers();
        await _tracker.RecordAsync(IntelAt("solo", 0, ("Lone Wolf", 4242)), CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        var units = _tracker.GetUnits();

        Assert.Single(units, u => !u.IsSolo);
        var solo = Assert.Single(units, u => u.IsSolo);
        Assert.Equal("Lone Wolf", solo.Name);
        Assert.Equal("p:Lone Wolf", solo.UnitKey);
        var pilots = units.SelectMany(u => u.ActiveMembers).Select(m => m.Name).ToList();
        Assert.Equal(pilots.Count, pilots.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Fact]
    public async Task RepeatedReportsInOneSystem_MarkThePilotAsCamping()
    {
        await _tracker.RecordAsync(IntelAt("c1", 25, ("Camper", 7)), CancellationToken.None);
        await _tracker.RecordAsync(IntelAt("c2", 12, ("Camper", 7)), CancellationToken.None);
        Assert.Null(_tracker.GetHostile("Camper")!.Camp);

        await _tracker.RecordAsync(IntelAt("c3", 1, ("Camper", 7)), CancellationToken.None);

        var camp = _tracker.GetHostile("Camper")!.Camp;
        Assert.NotNull(camp);
        Assert.Equal("Jita", camp.SystemName);
        Assert.Equal(3, camp.Reports);
    }

    private static IntelChatReport IntelCount(string key, double minutesAgo, int count, string system, params (string Name, long Id)[] pilots) => new()
    {
        DedupeKey = key, TimestampUtc = DateTime.UtcNow.AddMinutes(-minutesAgo), ChannelName = "intel", ReporterName = "scout", MessageText = "x",
        SourceFilePath = "f", Systems = [system], ShipClasses = [], ReportedShipNames = [], ReportedShipTypeIds = [], Alerts = [],
        ReportedHostileNames = pilots.Select(p => p.Name).ToList(),
        ReportedHostileCharacterIds = pilots.ToDictionary(p => p.Name, p => p.Id, StringComparer.OrdinalIgnoreCase),
        ReportedHostileCount = count
    };

    private static IntelChatReport KillmailAt(long killmailId, double minutesAgo, string system, int? victim, params IntelKillmailAttacker[] attackers) => new()
    {
        DedupeKey = $"km{killmailId}", TimestampUtc = DateTime.UtcNow.AddMinutes(-minutesAgo), ChannelName = "zKillboard",
        ReporterName = "zKillboard", MessageText = "Killmail", SourceFilePath = "z", Systems = [system], ShipClasses = [],
        ReportedShipNames = [], ReportedShipTypeIds = [], Alerts = [], ReportedHostileNames = [],
        Killmail = new IntelKillmailDetails { KillmailId = killmailId, VictimCharacterId = victim, Attackers = [.. attackers] }
    };

    private static IntelKillmailAttacker[] Fleet(int size, params int[] tracked) => Enumerable.Range(0, size)
        .Select(i => new IntelKillmailAttacker
        {
            CharacterId = i < tracked.Length ? tracked[i] : 200 + i, CorporationId = 10, AllianceId = 1, DamageDone = 10
        }).ToArray();

    /// <summary>The reported case: a 12-pilot fleet that lost 5 two hours ago, then the same 3 reported alone 1m ago.</summary>
    private async Task RecordTheraFleetThenSmallGangAsync()
    {
        _tracker.SetJumpGraphForTests(new JumpGraph([(30000142, 30000144)]));
        (string, long)[] gang = [("Pilot A", 7), ("Pilot B", 8), ("Pilot C", 9)];
        // The big fleet: intel named 8 of its 12, and 5 of those died.
        (string, long)[] fleet = [.. gang, .. Enumerable.Range(20, 5).Select(i => ($"Pilot {i}", (long)i))];
        await _tracker.RecordAsync(IntelCount("r1", 140, 12, "Perimeter", fleet), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(1, 135, "Perimeter", 1, Fleet(12, 7, 8, 9, 20, 21, 22, 23, 24)), CancellationToken.None);
        for (var i = 0; i < 5; i++)
        {
            await _tracker.RecordAsync(KillmailAt(10 + i, 130, "Perimeter", 20 + i,
                new IntelKillmailAttacker { CharacterId = 900 + i, CorporationId = 5, DamageDone = 10 }), CancellationToken.None);
        }

        await _tracker.RecordAsync(IntelCount("r2", 1, 3, "Jita", gang), CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);
    }

    [Fact]
    public async Task EarlierFleet_IsAPreviousRoam_AndTheGangIsSizedFromTheCurrentOne()
    {
        await RecordTheraFleetThenSmallGangAsync();

        var group = Assert.Single(_tracker.GetGroups());
        Assert.Equal(3, group.ActiveSize);
        Assert.Equal(0, group.Roster?.Lost ?? 0);
        Assert.NotNull(group.Session);
        var previous = Assert.IsType<PreviousRoam>(group.PreviousRoam);
        Assert.True(previous.PeakSize >= 12, $"peak {previous.PeakSize}");
        Assert.Equal(5, previous.Lost);
        Assert.Equal(1, group.TogetherConfidence);
        Assert.Equal(3, _tracker.GetHostile("Pilot A")!.ObservedGroupSize);
    }

    [Fact]
    public async Task ReportedAgainAfterAGap_AsksForARecentZkillCheck()
    {
        await RecordTheraFleetThenSmallGangAsync();

        Assert.Equal(new long[] { 7, 8, 9 }, _profiles.RecentRequested.Order().ToArray());
    }

    [Fact]
    public async Task RecentZkillKill_WithASmallGang_EndsTheBigFleetRoam()
    {
        await _tracker.RecordAsync(IntelCount("r1", 45, 30, "Jita", ("Pilot A", 7)), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(1, 40, "Jita", 1, Fleet(30, 7)), CancellationToken.None);
        _profiles.Profiles[7] = new PilotThreatProfile
        {
            CharacterId = 7, Name = "Pilot A", CapabilityScore = 20, Score = 20,
            RecentKills = [new RecentKillActivity(500, DateTime.UtcNow.AddMinutes(-10), 30000144, Attackers: 5, Allied: 4, IsLoss: false)]
        };
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        Assert.Equal(4, _tracker.GetHostile("Pilot A")!.ObservedGroupSize);
    }

    [Fact]
    public async Task BigFleetSeenTwoHoursAgo_WithNothingNewer_Fades()
    {
        _profiles.Profiles[7] = new PilotThreatProfile { CharacterId = 7, Name = "Pilot A", CapabilityScore = 20, Score = 20 };
        await _tracker.RecordAsync(IntelCount("r1", 118, 40, "Jita", ("Pilot A", 7)), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(1, 115, "Jita", 1, Fleet(40, 7)), CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);
        Assert.NotNull(_tracker.GetHostile("Pilot A"));

        var situation = Assert.IsType<ThreatSituation>(_profiles.LastSituation);
        Assert.True(situation.SizeFreshness < 0.5, $"freshness {situation.SizeFreshness}");
    }

    /// <summary>
    /// The reported case (Optimus Mecca +16): a pilot who flew with a gang 18h ago, died alone 80m ago, and is now
    /// reported on his own far away. Two of the gang were on a 17-pilot killmail 25m ago. He must not be sized at 17,
    /// and his report must not drag the group's position 28 jumps away.
    /// </summary>
    private async Task RecordOldGangThenLoneLossAsync()
    {
        // Jita - Perimeter, then a 30-jump chain out to "Far".
        var chain = new List<(long, long)> { (30000142, 30000144), (30000144, 31000001) };
        for (var i = 1; i < 29; i++) chain.Add((31000000 + i, 31000001 + i));
        chain.Add((31000029, 30000999));
        _tracker.SetJumpGraphForTests(new JumpGraph(chain));
        _tracker.SetSystemIdsForTests(new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase)
        {
            ["Jita"] = 30000142, ["Perimeter"] = 30000144, ["Near"] = 31000001, ["Far"] = 30000999
        });

        // Usual companions: seen together on three separate occasions (one fight's mails would count only once).
        (string, long)[] gang = [("Mecca", 7), ("Atlelin", 8), ("Loner", 9)];
        await _tracker.RecordAsync(IntelCount("old1", 1100, 10, "Perimeter", gang), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(1, 1060, "Perimeter", 1, Fleet(10, 7, 8, 9)), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(2, 1020, "Perimeter", 2, Fleet(10, 7, 8, 9)), CancellationToken.None);
        // His ship and pod, alone, 80m ago.
        await _tracker.RecordAsync(KillmailAt(3, 80, "Perimeter", 9,
            new IntelKillmailAttacker { CharacterId = 900, CorporationId = 5, AllianceId = 55, DamageDone = 10 }), CancellationToken.None);
        // The gang (two of its usual members) on a 17-pilot killmail 25m ago.
        await _tracker.RecordAsync(KillmailAt(4, 25, "Jita", 3, Fleet(17, 7, 8)), CancellationToken.None);
    }

    [Fact]
    public async Task LoneReportFarAway_AfterTheirLoss_IsNotSizedFromTheirOldGang()
    {
        await RecordOldGangThenLoneLossAsync();
        await _tracker.RecordAsync(IntelCount("now", 0, 1, "Far", ("Loner", 9)), CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        var loner = _tracker.GetHostile("Loner")!;
        Assert.Equal(1, loner.ObservedGroupSize);
        Assert.Null(loner.GroupKey);
        Assert.False(string.IsNullOrEmpty(loner.GroupSizeSource));

        var group = Assert.Single(_tracker.GetGroups());
        Assert.True(group.SplitOff.ContainsKey("Loner"), "Loner should be split off the group");
        Assert.Equal("Jita", group.LastSighting.SystemName);
        Assert.DoesNotContain(group.ActiveMembers, m => m.Name == "Loner");
        // He is tracked on his own instead.
        Assert.Contains(_tracker.GetUnits(), u => u.IsSolo && u.Name == "Loner");
    }

    [Fact]
    public async Task MemberReportedAloneNearTheGroup_StaysWithIt()
    {
        await RecordOldGangThenLoneLossAsync();
        await _tracker.RecordAsync(IntelCount("near", 5, 1, "Perimeter", ("Atlelin", 8)), CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        var group = Assert.Single(_tracker.GetGroups());
        Assert.False(group.SplitOff.ContainsKey("Atlelin"));
        Assert.Contains(group.ActiveMembers, m => m.Name == "Atlelin");
        Assert.NotNull(_tracker.GetHostile("Atlelin")!.GroupKey);
    }

    [Fact]
    public async Task KillmailsOlderThanTwoHours_DoNotSizeAPilotReportedAlone()
    {
        await _tracker.RecordAsync(IntelCount("r1", 200, 1, "Jita", ("Pilot A", 7)), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(1, 190, "Jita", 1, Fleet(20, 7)), CancellationToken.None);
        await _tracker.RecordAsync(IntelCount("r2", 0, 1, "Jita", ("Pilot A", 7)), CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        Assert.Equal(1, _tracker.GetHostile("Pilot A")!.ObservedGroupSize);
    }

    [Fact]
    public async Task OwnLoss_ResetsTheirSize_UntilSeenWithOthersAgain()
    {
        await _tracker.RecordAsync(IntelCount("r1", 40, 1, "Jita", ("Pilot A", 7)), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(1, 35, "Jita", 1, Fleet(12, 7)), CancellationToken.None);
        await _tracker.RecordAsync(KillmailAt(2, 20, "Jita", 7,
            new IntelKillmailAttacker { CharacterId = 900, CorporationId = 5, AllianceId = 55, DamageDone = 10 }), CancellationToken.None);
        await _tracker.RecordAsync(IntelCount("r2", 1, 1, "Jita", ("Pilot A", 7)), CancellationToken.None);
        await _tracker.RecomputeGroupsAsync(CancellationToken.None);

        var pilot = _tracker.GetHostile("Pilot A")!;
        Assert.Equal(1, pilot.ObservedGroupSize);
        Assert.Contains("loss", pilot.GroupSizeSource, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SightingRecorded_FiresOncePerPilot()
    {
        var raised = new List<string>();
        _tracker.SightingRecorded += (_, h) => raised.Add(h.Name);

        await _tracker.RecordAsync(Intel("r1", ("Pilot A", 7), ("Pilot B", 8)), CancellationToken.None);

        Assert.Equal(new[] { "Pilot A", "Pilot B" }, raised.Order().ToArray());
    }

    public void Dispose()
    {
        _store.Dispose();
        try { File.Delete(_path); } catch (IOException) { }
    }

    private sealed class FakeWatchlist(params ThreatWatchEntry[] entries) : IThreatWatchlist
    {
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<ThreatWatchEntry> Entries { get; } = entries;
        public ThreatWatchEntry? Find(string? name, long? characterId) =>
            Entries.FirstOrDefault(e => (characterId is not null && e.CharacterId == characterId)
                                        || string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        public Task LoadAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SaveAsync(IReadOnlyList<ThreatWatchEntry> entries, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void LearnCharacterId(string name, long characterId) { }
        public ThreatWatchEntry? FindCorporation(long? corporationId) =>
            corporationId is null ? null : Entries.FirstOrDefault(e => e.IsCorporation && e.CorporationId == corporationId);
    }

    private sealed class FakeProfiles : IPilotProfileService
    {
        public List<long> Requested { get; } = [];
        public event EventHandler<PilotThreatProfile>? ProfileUpdated { add { } remove { } }
        public Dictionary<long, PilotThreatProfile> Profiles { get; } = [];
        public ThreatSituation? LastSituation { get; private set; }
        public PilotThreatProfile? GetCached(long characterId) => Profiles.GetValueOrDefault(characterId);
        public void RequestProfile(long characterId, string name, int priority = 0) => Requested.Add(characterId);
        public List<long> RecentRequested { get; } = [];
        public void RequestRecentActivity(long characterId, string name) => RecentRequested.Add(characterId);
        public ThreatScoreResult Rescore(PilotThreatProfile profile, ThreatSituation situation, DateTime nowUtc)
        {
            LastSituation = situation;
            var capability = new ThreatScoreResult(profile.CapabilityScore, profile.Confidence, ThreatScoreCalculator.LevelFor(profile.CapabilityScore), []);
            return ThreatScoreCalculator.ApplySituation(capability, profile.Archetypes, profile.RecentKillTimesUtc, situation, nowUtc);
        }
    }

    private sealed class FakeIntelFeed : IIntelFeed
    {
        public event EventHandler<IntelChatReport>? ChannelMessageReceived { add { } remove { } }
        public event EventHandler<IntelChatReport>? ReportReceived { add { } remove { } }
        public event EventHandler<IReadOnlyDictionary<long, IntelSystemSnapshot>>? SnapshotUpdated { add { } remove { } }
        public IReadOnlyDictionary<long, IntelSystemSnapshot> Snapshot { get; } = new Dictionary<long, IntelSystemSnapshot>();
        public string? GetShipTypeName(int typeId) => null;
        public Task ApplySettingsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }

    private sealed class FakeNamesClient : IEsiPublicClient
    {
        public Task<IReadOnlyList<IncursionInfo>> GetIncursionsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, SystemKillInfo>> GetSystemKillsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, SystemJumpInfo>> GetSystemJumpsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<SovCampaignInfo>> GetSovereigntyCampaignsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<int, SovSystemClaimInfo>> GetSovereigntySystemsAsync(CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<IReadOnlyDictionary<long, string>> ResolveUniverseNamesAsync(IReadOnlyCollection<long> ids, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyDictionary<long, string>>(ids.ToDictionary(id => id, id => $"Pilot {id}"));
        public DateTimeOffset SovereigntyCampaignsNextFetchAtUtc => DateTimeOffset.MinValue;
        public DateTimeOffset SovereigntySystemsNextFetchAtUtc => DateTimeOffset.MinValue;
    }
}

public sealed class PilotProfileServiceTests : IDisposable
{
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"hisa-profile-{Guid.NewGuid():N}.db");
    // Killboard companions only count from the last couple of days.
    private static readonly string RecentKill = DateTime.UtcNow.AddHours(-6).ToString("yyyy-MM-ddTHH:mm:ssZ");
    private static readonly string RecentLoss = DateTime.UtcNow.AddHours(-12).ToString("yyyy-MM-ddTHH:mm:ssZ");

    [Fact]
    public async Task Process_BuildsQuickThenDeepProfile_AndCachesIt()
    {
        var handler = new RoutingHandler(request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            return path switch
            {
                "/api/stats/characterID/7/" => """{ "shipsDestroyed": 60, "shipsLost": 4, "dangerRatio": 90, "activepvp": { "kills": { "count": 6 } } }""",
                "/api/kills/characterID/7/" => """[ { "killmail_id": 1, "zkb": { "hash": "a", "labels": ["#:5+"] } } ]""",
                "/api/losses/characterID/7/" => """[ { "killmail_id": 2, "zkb": { "hash": "b", "labels": ["#:5+"] } } ]""",
                "/latest/characters/7/" => """{ "name": "Pilot A", "corporation_id": 98000001, "birthday": "2015-01-01T00:00:00Z" }""",
                "/latest/characters/7/corporationhistory/" => "[]",
                "/latest/killmails/1/a/" => $$"""{ "killmail_id": 1, "killmail_time": "{{RecentKill}}", "victim": { "character_id": 1, "ship_type_id": 670 }, "attackers": [ { "character_id": 7, "ship_type_id": 11963 }, { "character_id": 8, "ship_type_id": 22456 } ] }""",
                "/latest/killmails/2/b/" => $$"""{ "killmail_id": 2, "killmail_time": "{{RecentLoss}}", "victim": { "character_id": 7, "ship_type_id": 11963, "items": [ { "item_type_id": 28646, "flag": 28 } ] }, "attackers": [ { "character_id": 50 } ] }""",
                _ => null
            };
        });
        var factory = new FakeHttpClientFactory(handler);
        using var store = new ThreatIntelStore(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
        await store.InitializeAsync();
        var ships = new ShipTypeCatalog(new Dictionary<int, int> { [22456] = EveShipGroups.BlackOps, [11963] = EveShipGroups.ForceRecon });
        var service = new PilotProfileService(store,
            new ZkillboardApiClient(factory, NullLogger<ZkillboardApiClient>.Instance),
            new ThreatIntelEsiClient(factory, NullLogger<ThreatIntelEsiClient>.Instance),
            ships, new FakeSettings(), NullLogger<PilotProfileService>.Instance);
        var updates = new List<PilotThreatProfile>();
        service.ProfileUpdated += (_, p) => updates.Add(p);

        await service.ProcessAsync(7, "pilot a", CancellationToken.None);

        Assert.Equal(2, updates.Count);
        Assert.False(updates[0].DeepAnalysisComplete);
        var deep = updates[1];
        Assert.True(deep.DeepAnalysisComplete);
        Assert.Equal("Pilot A", deep.Name);
        Assert.True(deep.CynoFitSeen);
        Assert.True(deep.Archetypes.HasFlag(ThreatArchetype.HotDropper));
        Assert.Equal(2, deep.DeepKillmailCount);
        Assert.NotNull(await store.GetProfileAsync(7));
        Assert.NotNull(await store.GetKillmailJsonAsync(1));
        Assert.Equal([8L], (await store.GetCompanionsAsync(7, DateTime.UtcNow.AddDays(-30), 10)).Select(c => c.CharacterId));

        var requestsBefore = handler.Requests;
        await service.ProcessAsync(7, "pilot a", CancellationToken.None);
        Assert.Equal(requestsBefore, handler.Requests); // fresh profile: no network
    }

    [Fact]
    public async Task RecentActivity_KeepsTheLastHoursKills_WithTheirSideSize()
    {
        var recent = DateTime.UtcNow.AddMinutes(-20).ToString("yyyy-MM-ddTHH:mm:ssZ");
        var old = DateTime.UtcNow.AddHours(-5).ToString("yyyy-MM-ddTHH:mm:ssZ");
        var handler = new RoutingHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/api/kills/characterID/7/" => """[ { "killmail_id": 11, "zkb": { "hash": "a" } }, { "killmail_id": 12, "zkb": { "hash": "b" } } ]""",
            "/latest/killmails/11/a/" => $$"""{ "killmail_id": 11, "killmail_time": "{{recent}}", "solar_system_id": 30000144, "victim": { "character_id": 1 }, "attackers": [ { "character_id": 7, "corporation_id": 5, "alliance_id": 9 }, { "character_id": 8, "corporation_id": 6, "alliance_id": 9 }, { "character_id": 50, "corporation_id": 70 } ] }""",
            "/latest/killmails/12/b/" => $$"""{ "killmail_id": 12, "killmail_time": "{{old}}", "solar_system_id": 30000142, "victim": { "character_id": 2 }, "attackers": [ { "character_id": 7 } ] }""",
            _ => null
        });
        var factory = new FakeHttpClientFactory(handler);
        using var store = new ThreatIntelStore(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
        await store.InitializeAsync();
        await store.SaveProfileAsync(new PilotThreatProfile { CharacterId = 7, Name = "Pilot A", StatsFetchedUtc = DateTime.UtcNow });
        var service = new PilotProfileService(store,
            new ZkillboardApiClient(factory, NullLogger<ZkillboardApiClient>.Instance),
            new ThreatIntelEsiClient(factory, NullLogger<ThreatIntelEsiClient>.Instance),
            new ShipTypeCatalog(new Dictionary<int, int>()), new FakeSettings(), NullLogger<PilotProfileService>.Instance);

        await service.ProcessRecentActivityAsync(7, CancellationToken.None);

        var profile = service.GetCached(7)!;
        var kill = Assert.Single(profile.RecentKills);
        Assert.Equal(11, kill.KillmailId);
        Assert.Equal(30000144, kill.SystemId);
        Assert.Equal(3, kill.Attackers);
        Assert.Equal(2, kill.Allied);
        Assert.NotNull(profile.RecentKillsCheckedUtc);
    }

    public void Dispose()
    {
        try { File.Delete(_path); } catch (IOException) { }
    }

    private sealed class RoutingHandler(Func<HttpRequestMessage, string?> route) : HttpMessageHandler
    {
        public int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            var body = route(request);
            return Task.FromResult(body is null
                ? new HttpResponseMessage(HttpStatusCode.NotFound)
                : new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    private sealed class FakeHttpClientFactory(HttpMessageHandler handler) : IHttpClientFactory
    {
        public HttpClient CreateClient(string name) => new(handler, disposeHandler: false)
        {
            BaseAddress = new Uri(name == ZkillboardApiClient.ClientName ? "https://zkillboard.com/" : "https://esi.evetech.net/latest/")
        };
    }
}

internal sealed class FakeSettings : ISettingsService
{
    private readonly Dictionary<string, object?> _values = [];
    public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) =>
        Task.FromResult(_values.TryGetValue(key, out var v) ? (T?)v : default);
    public Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default)
    {
        _values[key] = value;
        return Task.CompletedTask;
    }
}

public sealed class GroupArchetypeTests
{
    private static TrackedHostile Pilot(string name, ThreatArchetype archetypes) => new()
    {
        Name = name,
        CharacterId = name.GetHashCode() & 0xFFFF,
        Profile = new PilotThreatProfile { CharacterId = 1, Name = name, Archetypes = archetypes },
        LastSighting = new HostileSighting
        {
            Name = name, SystemId = 1, TimestampUtc = DateTime.UtcNow, Source = HostileSightingSource.Intel, ReportKey = "r"
        }
    };

    [Fact]
    public void OneDropperInAFleet_IsANote_NotAFleetTag()
    {
        var members = Enumerable.Range(0, 7).Select(i => Pilot($"P{i}", ThreatArchetype.None)).Append(Pilot("Dropper", ThreatArchetype.HotDropper)).ToList();

        var (tags, notes) = HostileTrackerService.GroupArchetypes(members, members.Count, solo: false);

        Assert.False(tags.HasFlag(ThreatArchetype.HotDropper));
        Assert.Equal("1 member tagged Hot dropper: Dropper", Assert.Single(notes));
    }

    [Fact]
    public void TwoDroppers_TagTheFleet_AndPersonalTagsNeverDo()
    {
        var members = new[]
        {
            Pilot("A", ThreatArchetype.HotDropper | ThreatArchetype.NewCharacter), Pilot("B", ThreatArchetype.HotDropper | ThreatArchetype.NewCharacter),
            Pilot("C", ThreatArchetype.None), Pilot("D", ThreatArchetype.None), Pilot("E", ThreatArchetype.None), Pilot("F", ThreatArchetype.None),
            Pilot("G", ThreatArchetype.None), Pilot("H", ThreatArchetype.None), Pilot("I", ThreatArchetype.None), Pilot("J", ThreatArchetype.None)
        };

        var (tags, _) = HostileTrackerService.GroupArchetypes(members, members.Length, solo: false);

        Assert.True(tags.HasFlag(ThreatArchetype.HotDropper));
        Assert.False(tags.HasFlag(ThreatArchetype.NewCharacter));
    }
}
