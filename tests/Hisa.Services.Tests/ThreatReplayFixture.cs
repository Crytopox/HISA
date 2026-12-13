using System.Globalization;
using System.Text.Json;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;
using Hisa.Data.Database;
using Hisa.Services.ThreatIntel;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.Services.Tests;

/// <summary>
/// Loads a compact threat-replay fixture (see Fixtures/export-threat-replay.py) into a fresh store and replays it through
/// <see cref="HostileTrackerService"/> at a fixed time. Times in the file are unix milliseconds; sightings and participants
/// are column arrays; co-sightings are grouped per report with the report's size in the full database.
/// </summary>
internal sealed class ThreatReplayFixture : IDisposable
{
    private static readonly Lazy<JumpGraph> SharedGraph = new(() => ThreatReplayHarness.LoadJumpGraph(ThreatReplayHarness.RepoSdePath()));
    private static readonly Lazy<ShipTypeCatalog> SharedShips = new(() => LoadShips(ThreatReplayHarness.RepoSdePath()));

    /// <summary>Ship groups from the repo's SDE, so replays see hulls (Monitors, command ships) as the app does.</summary>
    private static ShipTypeCatalog LoadShips(string sdePath)
    {
        var groups = new Dictionary<int, int>();
        var names = new Dictionary<int, string>();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sdePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT t.typeID, t.groupID, t.typeName FROM invTypes t JOIN invGroups g ON g.groupID = t.groupID WHERE g.categoryID = 6";
        using var r = cmd.ExecuteReader();
        while (r.Read())
        {
            groups[r.GetInt32(0)] = r.GetInt32(1);
            if (!r.IsDBNull(2)) names[r.GetInt32(0)] = r.GetString(2);
        }

        return new ShipTypeCatalog(groups, names);
    }
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"hisa-replay-{Guid.NewGuid():N}.db");
    private ThreatIntelStore? _store;

    public static JumpGraph Graph => SharedGraph.Value;

    public required string FileName { get; init; }
    public DateTime NowUtc { get; private set; }
    public List<HostileSighting> Sightings { get; private set; } = [];
    public List<KillmailParticipant> Participants { get; private set; } = [];
    public List<HostileCoSighting> CoSightings { get; private set; } = [];
    public List<PilotThreatProfile> Profiles { get; private set; } = [];

    public static DateTime FromMs(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).UtcDateTime;

    public static DateTime ParseUtc(string iso) =>
        DateTime.Parse(iso, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

    /// <summary>Reads the file; with <paramref name="at"/>, replays as of that time (data after it is left out).</summary>
    public ThreatReplayFixture Read(string? at = null)
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", FileName)));
        var root = doc.RootElement;
        NowUtc = at is null ? FromMs(root.GetProperty("nowUtc").GetInt64()) : ParseUtc(at);
        var now = NowUtc;

        var sc = Columns(root.GetProperty("sightingColumns"));
        Sightings = root.GetProperty("sightings").EnumerateArray().Select(r => new HostileSighting
        {
            TimestampUtc = FromMs(r[sc["Stamp"]].GetInt64()),
            CharacterId = Long(r[sc["CharacterId"]]),
            Name = r[sc["Name"]].GetString()!,
            SystemId = r[sc["SystemId"]].GetInt64(),
            SystemName = r[sc["SystemName"]].GetString() ?? "",
            Source = (HostileSightingSource)r[sc["Source"]].GetInt32(),
            ReportKey = r[sc["ReportKey"]].GetString()!,
            ShipTypeId = (int?)Long(r[sc["ShipTypeId"]]),
            ReportedCount = (int)(Long(r[sc["ReportedCount"]]) ?? 0),
            KillmailId = Long(r[sc["KillmailId"]]),
            IsVictim = Long(r[sc["IsVictim"]]) == 1,
            Reporter = r[sc["Reporter"]].ValueKind == JsonValueKind.Null ? null : r[sc["Reporter"]].GetString(),
            KillmailRole = r[sc["KillmailRole"]].ValueKind == JsonValueKind.Null ? null : r[sc["KillmailRole"]].GetString(),
            AlliedCount = (int?)Long(r[sc["AlliedCount"]])
        }).Where(s => s.TimestampUtc <= now).ToList();

        var pc = Columns(root.GetProperty("participantColumns"));
        Participants = root.GetProperty("participants").EnumerateArray().Select(r => new KillmailParticipant(
            r[pc["KillmailId"]].GetInt64(), r[pc["CharacterId"]].GetInt64(),
            r[pc["Name"]].ValueKind == JsonValueKind.Null ? null : r[pc["Name"]].GetString(),
            Long(r[pc["CorporationId"]]), Long(r[pc["AllianceId"]]), (int?)Long(r[pc["ShipTypeId"]]),
            Long(r[pc["IsVictim"]]) == 1, r[pc["SystemId"]].GetInt64(), FromMs(r[pc["Stamp"]].GetInt64())))
            .Where(p => p.TimestampUtc <= now).ToList();

        // Co-sightings, padded with stand-in pilots so each report keeps the size it had in the full database.
        CoSightings = [];
        long filler = 9_000_000_000;
        foreach (var block in new[] { "history", "coSightings" })
        {
            if (!root.TryGetProperty(block, out var reports)) continue;
            foreach (var report in reports.EnumerateArray())
            {
                var at0 = FromMs(report[0].GetInt64());
                if (at0 > now) continue;
                var source = (HostileSightingSource)report[1].GetInt32();
                var size = report[2].GetInt32();
                var named = new HashSet<long>();
                foreach (var adj in report[3].EnumerateArray())
                {
                    var a = adj[0].GetInt64();
                    named.Add(a);
                    foreach (var b in adj[1].EnumerateArray())
                    {
                        CoSightings.Add(new HostileCoSighting(a, b.GetInt64(), at0, source));
                        named.Add(b.GetInt64());
                    }
                }

                var first = named.First();
                for (var i = named.Count; i < size; i++) CoSightings.Add(new HostileCoSighting(first, filler++, at0, source));
            }
        }

        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        Profiles = root.GetProperty("profiles").EnumerateArray().Select(p => p.Deserialize<PilotThreatProfile>(options)!).ToList();
        return this;
    }

    /// <summary>Builds the store and the tracker, warms it and computes groups as of <see cref="NowUtc"/>.</summary>
    /// <param name="fleetState">Fleet linking's state from an earlier replay time, as a live tracker would carry it.</param>
    public async Task<HostileTrackerService> ReplayAsync(FleetLinkState? fleetState = null)
    {
        var store = _store = new ThreatIntelStore(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
        await store.InitializeAsync();
        await store.AddSightingsAsync(Sightings, CoSightings);
        await store.AddParticipantsAsync(Participants);
        var profiles = new ThreatReplayHarness.StoreProfiles(store);
        foreach (var p in Profiles) profiles.Add(p);

        var tracker = new HostileTrackerService(new ThreatReplayHarness.NoFeed(), profiles, store, null!, null!, new FakeSettings(),
            NullLogger<HostileTrackerService>.Instance, ships: SharedShips.Value, clock: new ThreatReplayHarness.FixedClock(NowUtc));
        tracker.SetJumpGraphForTests(Graph);
        if (fleetState is not null) tracker.FleetState = fleetState;
        await tracker.WarmFromStoreAsync(CancellationToken.None, keepKillmailOnly: true);
        await tracker.RecomputeGroupsAsync(CancellationToken.None);
        return tracker;
    }

    private static Dictionary<string, int> Columns(JsonElement columns) =>
        columns.EnumerateArray().Select((c, i) => (c.GetString()!, i)).ToDictionary(x => x.Item1, x => x.i);

    private static long? Long(JsonElement e) => e.ValueKind == JsonValueKind.Null ? null : e.GetInt64();

    public void Dispose()
    {
        _store?.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }
}
