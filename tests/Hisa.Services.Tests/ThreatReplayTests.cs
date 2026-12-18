using System.Globalization;
using System.Text;
using System.Text.Json;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;
using Hisa.Data.Database;
using Hisa.Services.ThreatIntel;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.Services.Tests;

/// <summary>
/// Replays a copy of a real HISA database through the tracker at a fixed time and dumps the groups it infers.
/// Only runs when HISA_REPLAY_DB points at a database copy (never the live one: the store may migrate it).
/// Optional: HISA_REPLAY_NOW (ISO UTC), HISA_REPLAY_SDE (eve-hk-sde.db), HISA_REPLAY_OUT (report path).
/// </summary>
public sealed class ThreatReplayHarness
{
    [Fact]
    public async Task ReplayDatabase_DumpsGroups()
    {
        var db = Environment.GetEnvironmentVariable("HISA_REPLAY_DB");
        if (string.IsNullOrWhiteSpace(db) || !File.Exists(db)) return;
        var now = DateTime.Parse(Environment.GetEnvironmentVariable("HISA_REPLAY_NOW") ?? "2026-12-10T23:56:18Z",
            null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal);
        var sde = Environment.GetEnvironmentVariable("HISA_REPLAY_SDE") ?? RepoSdePath();
        var output = Environment.GetEnvironmentVariable("HISA_REPLAY_OUT") ?? Path.ChangeExtension(db, ".groups.txt");

        var connection = new SqliteConnectionStringBuilder { DataSource = db, Pooling = false }.ToString();
        using var store = new ThreatIntelStore(connection);
        await store.InitializeAsync();
        var profiles = new StoreProfiles(store);
        var tracker = new HostileTrackerService(new NoFeed(), profiles, store, null!, null!, new FakeSettings(),
            NullLogger<HostileTrackerService>.Instance, clock: new FixedClock(now));
        tracker.SetJumpGraphForTests(LoadJumpGraph(sde));
        await tracker.WarmFromStoreAsync(CancellationToken.None);
        foreach (var h in tracker.GetActiveHostiles(TimeSpan.FromHours(24)).Where(h => h.CharacterId is not null))
            await profiles.LoadAsync(h.CharacterId!.Value);
        await tracker.RecomputeGroupsAsync(CancellationToken.None);

        var sb = new StringBuilder();
        var groups = tracker.GetGroups();
        sb.AppendLine($"now {now:u}; groups {groups.Count}; units {tracker.GetUnits().Count}");
        sb.AppendLine($"sizes (active): {string.Join(", ", groups.Select(g => g.ActiveSize).OrderDescending())}");
        foreach (var g in groups.OrderByDescending(g => g.ActiveSize))
        {
            sb.AppendLine();
            sb.AppendLine($"== {g.Name} key={g.Key} active={g.ActiveSize} togetherNow={g.TogetherNow} tracked={g.ActiveMembers.Count} all={g.AllMembers.Count} cohesion={g.Cohesion} est={g.EstimatedSize} score={g.MaxScore}");
            sb.AppendLine($"   roster: {(g.Roster is null ? "-" : $"known {g.Roster.Known} active {g.Roster.Active} lost {g.Roster.Lost} lastmail {g.Roster.LastMailTotal} @ {g.Roster.LastMailUtc:HH:mm}")}");
            sb.AppendLine($"   session: {(g.Session is null ? "-" : $"{g.Session.StartUtc:HH:mm}-{g.Session.EndUtc:HH:mm} peak {g.Session.PeakSize} pilots {g.Session.Pilots.Count}")}");
            sb.AppendLine($"   members: {string.Join(", ", g.ActiveMembers.Select(m => $"{m.Name}@{m.LastSighting.SystemName} {(now - m.LastSighting.TimestampUtc).TotalMinutes:0}m{(m.LastSighting.IsVictim ? " (victim)" : "")}"))}");
            if (g.SplitOff.Count > 0) sb.AppendLine($"   split: {string.Join("; ", g.SplitOff.Select(kv => $"{kv.Key}: {kv.Value}"))}");
            sb.AppendLine($"   trail(2h): {string.Join(" > ", g.Trail.Where(t => now - t.TimestampUtc <= TimeSpan.FromHours(2)).Select(t => $"{t.SystemName} {(now - t.TimestampUtc).TotalMinutes:0}m {(t.Source == HostileSightingSource.Killmail ? "km" : "intel")}"))}");
        }

        File.WriteAllText(output, sb.ToString());
    }

    internal static string RepoSdePath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HISA.slnx"))) dir = dir.Parent;
        return Path.Combine(dir?.FullName ?? ".", "src", "Hisa.App", "Data", "eve-hk-sde.db");
    }

    internal static JumpGraph LoadJumpGraph(string sdePath)
    {
        var links = new List<(long, long)>();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sdePath, Mode = SqliteOpenMode.ReadOnly, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT fromSolarSystemID, toSolarSystemID FROM mapSolarSystemJumps";
        using var r = cmd.ExecuteReader();
        while (r.Read()) links.Add((r.GetInt64(0), r.GetInt64(1)));
        return new JumpGraph(links);
    }

    internal sealed class FixedClock(DateTime nowUtc) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => new(DateTime.SpecifyKind(nowUtc, DateTimeKind.Utc));
    }

    internal sealed class StoreProfiles(ThreatIntelStore store) : IPilotProfileService
    {
        private readonly Dictionary<long, PilotThreatProfile> _profiles = [];
        public void Add(PilotThreatProfile profile) => _profiles[profile.CharacterId] = profile;
        public event EventHandler<PilotThreatProfile>? ProfileUpdated { add { } remove { } }
        public async Task LoadAsync(long id)
        {
            if (!_profiles.ContainsKey(id) && await store.GetProfileAsync(id) is { } p) _profiles[id] = p;
        }
        public PilotThreatProfile? GetCached(long characterId) => _profiles.GetValueOrDefault(characterId);
        public void RequestProfile(long characterId, string name, int priority = 0) { }
        public void RequestRecentActivity(long characterId, string name) { }
        public ThreatScoreResult Rescore(PilotThreatProfile profile, ThreatSituation situation, DateTime nowUtc)
        {
            var capability = new ThreatScoreResult(profile.CapabilityScore, profile.Confidence, ThreatScoreCalculator.LevelFor(profile.CapabilityScore), []);
            return ThreatScoreCalculator.ApplySituation(capability, profile.Archetypes, profile.RecentKillTimesUtc, situation, nowUtc);
        }
    }

    internal sealed class NoFeed : IIntelFeed
    {
        public event EventHandler<IntelChatReport>? ChannelMessageReceived { add { } remove { } }
        public event EventHandler<IntelChatReport>? ReportReceived { add { } remove { } }
        public event EventHandler<IReadOnlyDictionary<long, IntelSystemSnapshot>>? SnapshotUpdated { add { } remove { } }
        public IReadOnlyDictionary<long, IntelSystemSnapshot> Snapshot { get; } = new Dictionary<long, IntelSystemSnapshot>();
        public string? GetShipTypeName(int typeId) => null;
        public Task ApplySettingsAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}

/// <summary>
/// Real data from 2026-12-10 23:56 UTC: an alliance's pilots out in several separate gangs (Lantorn, C-FP70, OAIG-0 →
/// TP7-KE, earlier in GIH-ZG, Amamake, Basan...) were fused into one 44-member "RHlNOX +14" group, and Optimus Mecca,
/// alone after losing a shuttle and pod at 22:20 (outside the map, so only zKill knows), was sized from it.
/// </summary>
public sealed class ThreatReplayRegressionTests : IDisposable
{
    private static readonly long OptimusMecca = 96548383;
    private readonly string _path = Path.Combine(Path.GetTempPath(), $"hisa-replay-{Guid.NewGuid():N}.db");
    private static readonly Lazy<JumpGraph> Graph = new(() => ThreatReplayHarness.LoadJumpGraph(ThreatReplayHarness.RepoSdePath()));
    private ThreatIntelStore? _store;

    /// <param name="at">Replay as of this time (data after it is left out); the export's own time by default.</param>
    private async Task<(HostileTrackerService Tracker, DateTime Now)> LoadAsync(string? at = null)
    {
        using var fixture = JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", "threat-replay-2026-12-10.json")));
        var root = fixture.RootElement;
        static DateTime Time(JsonElement e) => DateTime.Parse(e.GetString()!, CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);
        static long? Long(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? v.GetInt64() : null;
        static int? Int(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? v.GetInt32() : null;
        static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) ? v.GetString() : null;
        var now = at is null ? Time(root.GetProperty("nowUtc"))
            : DateTime.Parse(at, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal);

        var sightings = root.GetProperty("sightings").EnumerateArray().Select(s => new HostileSighting
        {
            CharacterId = Long(s, "CharacterId"), Name = Str(s, "Name")!, SystemId = Long(s, "SystemId")!.Value,
            SystemName = Str(s, "SystemName") ?? "", TimestampUtc = Time(s.GetProperty("Time")),
            Source = (HostileSightingSource)Int(s, "Source")!.Value, ReportKey = Str(s, "ReportKey")!, ShipTypeId = Int(s, "ShipTypeId"),
            ReportedCount = Int(s, "ReportedCount") ?? 0, KillmailId = Long(s, "KillmailId"), IsVictim = Int(s, "IsVictim") == 1,
            Reporter = Str(s, "Reporter"), KillmailRole = Str(s, "KillmailRole"), AlliedCount = Int(s, "AlliedCount")
        }).Where(s => s.TimestampUtc <= now).ToList();

        // Co-sightings, padded with stand-in pilots so each report keeps the size it had in the full database.
        var coSightings = new List<HostileCoSighting>();
        long filler = 9_000_000_000;
        foreach (var report in root.GetProperty("coSightings").EnumerateArray().Select(r => (A: r[0].GetInt64(), B: r[1].GetInt64(),
                     At: Time(r[2]), Source: (HostileSightingSource)r[3].GetInt32(), Size: r[4].GetInt32()))
                     .Where(r => r.At <= now).GroupBy(r => (r.At, r.Source)))
        {
            coSightings.AddRange(report.Select(r => new HostileCoSighting(r.A, r.B, r.At, r.Source)));
            var named = report.SelectMany(r => new[] { r.A, r.B }).Distinct().ToList();
            for (var i = named.Count; i < report.First().Size; i++)
                coSightings.Add(new HostileCoSighting(named[0], filler++, report.Key.At, report.Key.Source));
        }

        var participants = root.GetProperty("participants").EnumerateArray().Select(p => new KillmailParticipant(
            Long(p, "KillmailId")!.Value, Long(p, "CharacterId")!.Value, null, Long(p, "CorporationId"), Long(p, "AllianceId"),
            Int(p, "ShipTypeId"), Int(p, "IsVictim") == 1, Long(p, "SystemId")!.Value, Time(p.GetProperty("Time"))))
            .Where(p => p.TimestampUtc <= now).ToList();

        var store = _store = new ThreatIntelStore(new SqliteConnectionStringBuilder { DataSource = _path, Pooling = false }.ToString());
        await store.InitializeAsync();
        await store.AddSightingsAsync(sightings, coSightings);
        await store.AddParticipantsAsync(participants);
        var profiles = new ThreatReplayHarness.StoreProfiles(store);
        var options = new JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        foreach (var p in root.GetProperty("profiles").EnumerateArray())
            profiles.Add(p.Deserialize<PilotThreatProfile>(options)!);

        var tracker = new HostileTrackerService(new ThreatReplayHarness.NoFeed(), profiles, store, null!, null!, new FakeSettings(),
            NullLogger<HostileTrackerService>.Instance, clock: new ThreatReplayHarness.FixedClock(now));
        tracker.SetJumpGraphForTests(Graph.Value);
        await tracker.WarmFromStoreAsync(CancellationToken.None);
        await tracker.RecomputeGroupsAsync(CancellationToken.None);
        return (tracker, now);
    }

    [Theory]
    [InlineData("2026-12-10T23:54:30Z")] // just after "OPTIMUS MECCA GPLB-C": the card showed "RHINOX +14" with him in it
    [InlineData(null)]                    // the export, 23:56:18
    public async Task OptimusMecca_AloneAfterHisLoss_IsInNoGroupAndNotSizedFromOne(string? at)
    {
        var (tracker, _) = await LoadAsync(at);

        Assert.DoesNotContain(tracker.GetGroups(), g => g.ActiveMembers.Any(m => m.CharacterId == OptimusMecca));
        var optimus = tracker.GetHostile("Optimus Mecca")!;
        Assert.Null(optimus.GroupKey);
        Assert.Equal(1, optimus.ObservedGroupSize);
        Assert.Contains(tracker.GetUnits(), u => u.IsSolo && u.Name == "Optimus Mecca");
        // Hanbo HAN and GAnnio are out as a pair. He last flew with them five days earlier (12-05), past the two days
        // groups look at, so he isn't one of theirs any more and isn't listed as having split off from them either.
        var pair = Assert.Single(tracker.GetGroups(), g => g.ActiveMembers.Any(m => m.Name == "Hanbo HAN"));
        Assert.Equal(new[] { "GAnnio", "Hanbo HAN" }, pair.ActiveMembers.Select(m => m.Name).Order());
        Assert.False(pair.SplitOff.ContainsKey("Optimus Mecca"));
        Assert.True(pair.ActiveSize <= 3, $"pair sized {pair.ActiveSize}");
    }

    [Fact]
    public async Task SeparateGangsOfOneAlliance_AreSeparateGroups()
    {
        var (tracker, now) = await LoadAsync();
        var groups = tracker.GetGroups();

        // Lantorn and C-FP70 are 22 jumps apart; their killmails were 2 minutes apart. Two gangs, never one.
        var lantorn = Assert.Single(groups, g => g.ActiveMembers.Any(m => m.Name == "RHlNOX"));
        var cfp = Assert.Single(groups, g => g.ActiveMembers.Any(m => m.Name == "Zigam"));
        Assert.NotEqual(lantorn.Key, cfp.Key);
        Assert.DoesNotContain(lantorn.ActiveMembers, m => m.Name is "Zigam" or "Hanbo HAN" or "GAnnio" or "Red Intel");
        Assert.True(lantorn.ActiveSize <= 11, $"Lantorn gang sized {lantorn.ActiveSize} (its killmail had 11 attackers)");

        foreach (var group in groups)
        {
            // Nobody in a group is a member last seen hours ago.
            Assert.All(group.ActiveMembers, m => Assert.True(now - m.LastSighting.TimestampUtc <= GroupPresence.Window, $"{group.Name}: {m.Name}"));
            // A group's recent trail is one plausible path: no two sightings minutes apart and many jumps apart.
            var recent = group.Trail.Where(t => now - t.TimestampUtc <= GroupPresence.Window).ToList();
            for (var i = 1; i < recent.Count; i++)
            {
                var jumps = Graph.Value.Distance(recent[i - 1].SystemId, recent[i].SystemId, 60);
                Assert.True(jumps is null || jumps <= GroupPresence.Reach(recent[i].TimestampUtc - recent[i - 1].TimestampUtc),
                    $"{group.Name}: {recent[i - 1].SystemName} → {recent[i].SystemName} ({jumps}j)");
            }
        }
    }

    public void Dispose()
    {
        _store?.Dispose();
        SqliteConnection.ClearAllPools();
        try { File.Delete(_path); } catch (IOException) { }
    }
}
