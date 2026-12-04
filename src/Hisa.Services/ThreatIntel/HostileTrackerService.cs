using System.Threading.Channels;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;
using Hisa.Data.Database;
using Hisa.Esi.Clients;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.ThreatIntel;

/// <summary>
/// Records hostile sightings from intel reports and killmails, keeps the recent ones in memory for the UI,
/// asks the profile service to profile every confirmed pilot, and prunes history past the retention window.
/// </summary>
public sealed class HostileTrackerService : BackgroundService, IHostileTracker
{
    public const string RetentionDaysSettingsKey = "ThreatIntel.RetentionDays";
    public const int DefaultRetentionDays = 30;
    private static readonly TimeSpan MemoryWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(6);
    private static readonly TimeSpan ChangedThrottle = TimeSpan.FromMilliseconds(400);
    private const int RecentSightingsPerPilot = 25;

    private readonly IIntelFeed _intelFeed;
    private readonly IPilotProfileService _profiles;
    private readonly IHostileSightingStore _store;
    private readonly ISdeDatabase _sde;
    private readonly IEsiPublicClient _esi;
    private readonly ISettingsService _settings;
    private readonly ILogger<HostileTrackerService> _logger;
    private readonly Channel<IntelChatReport> _reports = Channel.CreateBounded<IntelChatReport>(
        new BoundedChannelOptions(2048) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });
    private readonly object _gate = new();
    private readonly Dictionary<string, List<HostileSighting>> _recentByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<long, string> _nameById = [];
    private Dictionary<string, long>? _systemIdByName;
    private int _changedPending;
    private readonly IMapDataService? _mapData;
    private JumpGraph _jumpGraph = JumpGraph.Empty;
    private IReadOnlyList<HostileGroupView> _groups = [];
    private Dictionary<long, long> _groupKeyByCharacterId = [];
    private int _groupsDirty = 1;
    private static readonly TimeSpan GroupActiveWindow = TimeSpan.FromHours(6);
    private static readonly TimeSpan GroupRecomputeInterval = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan GroupSizeWindow = TimeSpan.FromHours(2);

    public HostileTrackerService(
        IIntelFeed intelFeed,
        IPilotProfileService profiles,
        IHostileSightingStore store,
        ISdeDatabase sde,
        IEsiPublicClient esi,
        ISettingsService settings,
        ILogger<HostileTrackerService> logger,
        IMapDataService? mapData = null)
    {
        _mapData = mapData;
        _intelFeed = intelFeed;
        _profiles = profiles;
        _store = store;
        _sde = sde;
        _esi = esi;
        _settings = settings;
        _logger = logger;
    }

    public event EventHandler? Changed;

    public IReadOnlyList<TrackedHostile> GetActiveHostiles(TimeSpan window)
    {
        var now = DateTime.UtcNow;
        var since = now - window;
        lock (_gate)
        {
            return _recentByName
                .Where(pair => pair.Value.Count > 0 && pair.Value[^1].TimestampUtc >= since)
                .Select(pair => BuildTracked(pair.Key, pair.Value, now))
                .OrderByDescending(t => t.Profile?.Score ?? -1)
                .ThenByDescending(t => t.LastSighting.TimestampUtc)
                .ToList();
        }
    }

    public TrackedHostile? GetHostile(string name)
    {
        lock (_gate)
        {
            return _recentByName.TryGetValue(name, out var list) && list.Count > 0
                ? BuildTracked(name, list, DateTime.UtcNow)
                : null;
        }
    }

    public Task<IReadOnlyList<HostileSighting>> GetHistoryAsync(long characterId, int limit, CancellationToken cancellationToken = default) =>
        _store.GetCharacterSightingsAsync(characterId, limit, cancellationToken);

    public async Task<IReadOnlyList<HostileCompanion>> GetCompanionsAsync(long characterId, int limit, CancellationToken cancellationToken = default)
    {
        var retention = await GetRetentionAsync(cancellationToken);
        var rows = await _store.GetCompanionsAsync(characterId, DateTime.UtcNow - retention, limit, cancellationToken);
        if (rows.Count == 0) return [];

        List<long> missing;
        lock (_gate)
        {
            missing = rows.Select(r => r.CharacterId).Where(id => !_nameById.ContainsKey(id)).ToList();
        }

        if (missing.Count > 0)
        {
            try
            {
                var names = await _esi.ResolveUniverseNamesAsync(missing, cancellationToken);
                lock (_gate)
                {
                    foreach (var (id, name) in names) _nameById[id] = name;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogDebug(ex, "Failed to resolve companion names.");
            }
        }

        lock (_gate)
        {
            return rows
                .Select(r => new HostileCompanion(r.CharacterId, _nameById.TryGetValue(r.CharacterId, out var n) ? n : $"#{r.CharacterId}", r.Count))
                .ToList();
        }
    }

    public JumpGraph JumpGraph => _jumpGraph;

    public IReadOnlyList<HostileGroupView> GetGroups() => Volatile.Read(ref _groups);

    public async Task<MovementSummary> GetLongTermMovementAsync(IReadOnlyCollection<long> characterIds, CancellationToken cancellationToken = default)
    {
        var retention = await GetRetentionAsync(cancellationToken);
        var sightings = await _store.GetSightingsForCharactersAsync(characterIds, DateTime.UtcNow - retention, 2000, cancellationToken);
        return MovementAnalysis.Summarize(CollapseTrail(sightings), _jumpGraph);
    }

    internal void SetJumpGraphForTests(JumpGraph graph) => _jumpGraph = graph;

    public override Task StartAsync(CancellationToken cancellationToken)
    {
        _intelFeed.ReportReceived += OnReportReceived;
        _profiles.ProfileUpdated += OnProfileUpdated;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _intelFeed.ReportReceived -= OnReportReceived;
        _profiles.ProfileUpdated -= OnProfileUpdated;
        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _store.InitializeAsync(stoppingToken);
            await PruneAsync(stoppingToken);
            await WarmFromStoreAsync(stoppingToken);
            if (_mapData is not null)
            {
                _jumpGraph = JumpGraph.FromMapGraph(await _mapData.GetSystemJumpGraphAsync(stoppingToken));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to initialize hostile tracking.");
        }

        _ = RunGroupLoopAsync(stoppingToken);
        var nextPrune = DateTime.UtcNow + PruneInterval;
        while (!stoppingToken.IsCancellationRequested)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(1));
            try
            {
                var report = await _reports.Reader.ReadAsync(timeout.Token);
                await RecordAsync(report, stoppingToken);
            }
            catch (OperationCanceledException) when (!stoppingToken.IsCancellationRequested)
            {
                // Idle minute: fall through to housekeeping.
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to record hostile sighting.");
            }

            if (DateTime.UtcNow >= nextPrune)
            {
                nextPrune = DateTime.UtcNow + PruneInterval;
                try
                {
                    await PruneAsync(stoppingToken);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    _logger.LogWarning(ex, "Failed to prune hostile sightings.");
                }
            }
        }
    }

    private void OnReportReceived(object? sender, IntelChatReport report)
    {
        if (report.IsClear || report.IsQuery) return;
        if (report.ReportedHostileNames.Count == 0 && report.Killmail is null) return;
        _reports.Writer.TryWrite(report);
    }

    private void OnProfileUpdated(object? sender, PilotThreatProfile profile)
    {
        lock (_gate)
        {
            if (!string.IsNullOrWhiteSpace(profile.Name)) _nameById[profile.CharacterId] = profile.Name;
        }

        Interlocked.Exchange(ref _groupsDirty, 1);
        RaiseChanged();
    }

    internal async Task RecordAsync(IntelChatReport report, CancellationToken cancellationToken)
    {
        var (sightings, coSightings) = report.Killmail is null
            ? BuildIntelSightings(report)
            : BuildKillmailSightings(report);
        if (sightings.Count == 0) return;

        if (report.Killmail is not null)
        {
            await FillUnknownNamesAsync(sightings, cancellationToken);
            sightings = sightings.Select(s => s.Name.StartsWith('#') && s.CharacterId is { } id && TryGetName(id, out var n)
                ? s with { Name = n }
                : s).ToList();
        }

        await _store.AddSightingsAsync(sightings, coSightings, cancellationToken);

        lock (_gate)
        {
            foreach (var sighting in sightings)
            {
                if (!_recentByName.TryGetValue(sighting.Name, out var list))
                {
                    _recentByName[sighting.Name] = list = [];
                }

                if (list.Any(s => s.ReportKey == sighting.ReportKey)) continue;
                list.Add(sighting);
                list.Sort((a, b) => a.TimestampUtc.CompareTo(b.TimestampUtc));
                if (list.Count > RecentSightingsPerPilot) list.RemoveRange(0, list.Count - RecentSightingsPerPilot);
                if (sighting.CharacterId is { } id) _nameById[id] = sighting.Name;
            }

            TrimMemory(DateTime.UtcNow);
        }

        Interlocked.Exchange(ref _groupsDirty, 1);

        foreach (var sighting in sightings.Where(s => s.CharacterId is not null))
        {
            // Intel names are what people are actively reporting: profile them first.
            _profiles.RequestProfile(sighting.CharacterId!.Value, sighting.Name,
                priority: sighting.Source == HostileSightingSource.Intel ? 10 : 5);
        }

        RaiseChanged();
    }

    internal (List<HostileSighting>, List<HostileCoSighting>) BuildIntelSightings(IntelChatReport report)
    {
        var sightings = new List<HostileSighting>();
        if (report.Systems.Count == 0) return (sightings, []);
        var systemName = report.Systems[0];
        var systemId = ResolveSystemId(systemName);
        if (systemId is null) return (sightings, []);

        var shipByPilot = report.ReportedPilotShips
            .GroupBy(p => p.PilotName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First().ShipTypeId, StringComparer.OrdinalIgnoreCase);
        foreach (var name in report.ReportedHostileNames.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            sightings.Add(new HostileSighting
            {
                CharacterId = report.ReportedHostileCharacterIds.TryGetValue(name, out var id) ? id : null,
                Name = name,
                SystemId = systemId.Value,
                SystemName = systemName,
                TimestampUtc = report.TimestampUtc,
                Source = HostileSightingSource.Intel,
                ReportKey = report.DedupeKey,
                ShipTypeId = shipByPilot.TryGetValue(name, out var ship) ? ship : null,
                ReportedCount = Math.Max(1, report.ReportedHostileCount)
            });
        }

        return (sightings, PairUp(sightings, report.TimestampUtc, HostileSightingSource.Intel));
    }

    /// <summary>
    /// The killmail feed covers the whole universe, so only mails involving a pilot already tracked from intel are
    /// recorded — and then every attacker on it, which is how "Pilot A +3" in intel becomes "Pilot A +9" here.
    /// </summary>
    internal (List<HostileSighting>, List<HostileCoSighting>) BuildKillmailSightings(IntelChatReport report)
    {
        var killmail = report.Killmail!;
        var sightings = new List<HostileSighting>();
        if (report.Systems.Count == 0) return (sightings, []);
        var systemName = report.Systems[0];
        var systemId = ResolveSystemId(systemName);
        if (systemId is null) return (sightings, []);

        var attackers = killmail.Attackers.Where(a => a.CharacterId is > 0).ToList();
        bool involvesTracked;
        lock (_gate)
        {
            involvesTracked = attackers.Any(a => IsTracked(a.CharacterId!.Value))
                || (killmail.VictimCharacterId is { } victim && IsTracked(victim));
        }

        if (!involvesTracked) return (sightings, []);
        var key = $"km:{killmail.KillmailId}";
        foreach (var attacker in attackers)
        {
            var id = (long)attacker.CharacterId!.Value;
            sightings.Add(new HostileSighting
            {
                CharacterId = id,
                Name = string.IsNullOrWhiteSpace(attacker.Name) ? (TryGetName(id, out var n) ? n : $"#{id}") : attacker.Name,
                SystemId = systemId.Value,
                SystemName = systemName,
                TimestampUtc = report.TimestampUtc,
                Source = HostileSightingSource.Killmail,
                ReportKey = key,
                ShipTypeId = attacker.ShipTypeId,
                ReportedCount = killmail.Attackers.Count,
                KillmailId = killmail.KillmailId
            });
        }

        var coSightings = PairUp(sightings, report.TimestampUtc, HostileSightingSource.Killmail);
        if (killmail.VictimCharacterId is { } victimId)
        {
            lock (_gate)
            {
                // A tracked pilot dying is a sighting too (they were there), but not a companion of the attackers.
                if (IsTracked(victimId))
                {
                    sightings.Add(new HostileSighting
                    {
                        CharacterId = victimId,
                        Name = string.IsNullOrWhiteSpace(killmail.VictimName) ? (TryGetName(victimId, out var vn) ? vn : $"#{victimId}") : killmail.VictimName,
                        SystemId = systemId.Value,
                        SystemName = systemName,
                        TimestampUtc = report.TimestampUtc,
                        Source = HostileSightingSource.Killmail,
                        ReportKey = key,
                        ShipTypeId = killmail.VictimShipTypeId,
                        ReportedCount = 1,
                        KillmailId = killmail.KillmailId,
                        IsVictim = true
                    });
                }
            }
        }

        return (sightings, coSightings);
    }

    private static List<HostileCoSighting> PairUp(List<HostileSighting> sightings, DateTime timestampUtc, HostileSightingSource source)
    {
        var ids = sightings.Where(s => s.CharacterId is not null).Select(s => s.CharacterId!.Value).Distinct().ToList();
        var pairs = new List<HostileCoSighting>();
        for (var i = 0; i < ids.Count; i++)
        for (var j = i + 1; j < ids.Count; j++)
        {
            pairs.Add(new HostileCoSighting(ids[i], ids[j], timestampUtc, source));
        }

        return pairs;
    }

    private bool IsTracked(long characterId)
    {
        // Caller holds _gate.
        var since = DateTime.UtcNow - MemoryWindow;
        return _nameById.TryGetValue(characterId, out var name)
            && _recentByName.TryGetValue(name, out var list)
            && list.Any(s => s.TimestampUtc >= since);
    }

    private bool TryGetName(long id, out string name)
    {
        lock (_gate)
        {
            if (_nameById.TryGetValue(id, out var found))
            {
                name = found;
                return true;
            }
        }

        name = string.Empty;
        return false;
    }

    private async Task FillUnknownNamesAsync(IReadOnlyList<HostileSighting> sightings, CancellationToken cancellationToken)
    {
        var missing = sightings.Where(s => s.CharacterId is { } id && !TryGetName(id, out _)).Select(s => s.CharacterId!.Value).ToList();
        if (missing.Count == 0) return;
        try
        {
            var names = await _esi.ResolveUniverseNamesAsync(missing, cancellationToken);
            lock (_gate)
            {
                foreach (var (id, name) in names) _nameById[id] = name;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogDebug(ex, "Failed to resolve killmail attacker names.");
        }
    }

    private TrackedHostile BuildTracked(string name, List<HostileSighting> list, DateTime now)
    {
        var last = list[^1];
        var characterId = list.LastOrDefault(s => s.CharacterId is not null)?.CharacterId;
        var recent24 = list.Count(s => now - s.TimestampUtc <= MemoryWindow);
        var profile = characterId is { } id ? _profiles.GetCached(id) : null;
        if (profile is not null)
        {
            var rescored = _profiles.Rescore(profile, recent24, now);
            profile = WithScore(profile, rescored);
        }

        return new TrackedHostile
        {
            Name = name,
            CharacterId = characterId,
            Profile = profile,
            LastSighting = last,
            SightingsLast24Hours = recent24,
            RecentSightings = list.AsEnumerable().Reverse().ToList(),
            Movement = MovementAnalysis.Summarize(list, _jumpGraph),
            GroupKey = characterId is { } cid && _groupKeyByCharacterId.TryGetValue(cid, out var key) ? key : null
        };
    }

    private static PilotThreatProfile WithScore(PilotThreatProfile p, ThreatScoreResult score) => new()
    {
        CharacterId = p.CharacterId, Name = p.Name, CorporationId = p.CorporationId, AllianceId = p.AllianceId,
        BirthdayUtc = p.BirthdayUtc, SecurityStatus = p.SecurityStatus, Archetypes = p.Archetypes,
        Score = score.Score, Confidence = score.Confidence, Level = score.Level, Reasons = score.Reasons,
        Signals = p.Signals, DeepKillmailCount = p.DeepKillmailCount, TopShips = p.TopShips, TopSystems = p.TopSystems,
        ActivityByHour = p.ActivityByHour, KillsLast7Days = p.KillsLast7Days, KillsLast90Days = p.KillsLast90Days,
        ShipsDestroyed = p.ShipsDestroyed, ShipsLost = p.ShipsLost, DangerRatio = p.DangerRatio, SoloRatio = p.SoloRatio,
        MedianGangSize = p.MedianGangSize, CynoFitSeen = p.CynoFitSeen, BlackOpsDropShare = p.BlackOpsDropShare,
        CapitalDropShare = p.CapitalDropShare, LastKillmailUtc = p.LastKillmailUtc, StatsFetchedUtc = p.StatsFetchedUtc,
        DeepFetchedUtc = p.DeepFetchedUtc, DeepAnalysisComplete = p.DeepAnalysisComplete, Stats = p.Stats
    };

    private void TrimMemory(DateTime now)
    {
        // Caller holds _gate.
        var cutoff = now - MemoryWindow;
        foreach (var name in _recentByName.Where(p => p.Value.Count == 0 || p.Value[^1].TimestampUtc < cutoff).Select(p => p.Key).ToList())
        {
            _recentByName.Remove(name);
        }
    }

    private async Task WarmFromStoreAsync(CancellationToken cancellationToken)
    {
        var recent = await _store.GetSightingsSinceAsync(DateTime.UtcNow - MemoryWindow, 5000, cancellationToken);
        lock (_gate)
        {
            foreach (var sighting in recent.OrderBy(s => s.TimestampUtc))
            {
                if (!_recentByName.TryGetValue(sighting.Name, out var list))
                {
                    _recentByName[sighting.Name] = list = [];
                }

                list.Add(sighting);
                if (list.Count > RecentSightingsPerPilot) list.RemoveAt(0);
                if (sighting.CharacterId is { } id) _nameById[id] = sighting.Name;
            }
        }

        foreach (var (name, id) in recent.Where(s => s.CharacterId is not null)
                     .GroupBy(s => s.CharacterId!.Value).Select(g => (g.First().Name, g.Key)))
        {
            _profiles.RequestProfile(id, name, priority: 1);
        }

        RaiseChanged();
    }

    private async Task PruneAsync(CancellationToken cancellationToken)
    {
        var retention = await GetRetentionAsync(cancellationToken);
        var removed = await _store.PruneAsync(DateTime.UtcNow - retention, cancellationToken);
        if (removed > 0) _logger.LogInformation("Pruned {Count} threat intel rows older than {Days} days.", removed, retention.TotalDays);
    }

    private async Task<TimeSpan> GetRetentionAsync(CancellationToken cancellationToken)
    {
        var days = await _settings.GetAsync<int?>(RetentionDaysSettingsKey, cancellationToken) ?? DefaultRetentionDays;
        return TimeSpan.FromDays(Math.Clamp(days, 1, 365));
    }

    private Dictionary<string, long> SystemIds()
    {
        if (_systemIdByName is { } cached) return cached;
        var map = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        try
        {
            using var connection = _sde.CreateConnection();
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT solarSystemID, solarSystemName FROM mapSolarSystems";
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (!reader.IsDBNull(1)) map[reader.GetString(1)] = reader.GetInt64(0);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load solar systems for hostile tracking.");
        }

        return _systemIdByName = map;
    }

    internal void SetSystemIdsForTests(Dictionary<string, long> map) => _systemIdByName = map;

    private long? ResolveSystemId(string systemName) =>
        SystemIds().TryGetValue(systemName, out var id) ? id : null;

    private async Task RunGroupLoopAsync(CancellationToken stoppingToken)
    {
        var lastRun = DateTime.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(GroupRecomputeInterval, stoppingToken);
                // Recompute when something changed, and at least every minute so ages and decay move on.
                if (Interlocked.Exchange(ref _groupsDirty, 0) == 0 && DateTime.UtcNow - lastRun < TimeSpan.FromMinutes(1)) continue;
                lastRun = DateTime.UtcNow;
                await RecomputeGroupsAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to infer hostile groups.");
            }
        }
    }

    internal async Task RecomputeGroupsAsync(CancellationToken cancellationToken)
    {
        var now = DateTime.UtcNow;
        var active = GetActiveHostiles(GroupActiveWindow).Where(h => h.CharacterId is not null).ToList();
        var byId = active.GroupBy(h => h.CharacterId!.Value).ToDictionary(g => g.Key, g => g.First());
        var members = byId.Values.Select(h => new GroupMember(h.CharacterId!.Value, h.Name,
            h.Profile?.CorporationId ?? 0, h.Profile?.AllianceId)).ToList();
        var retention = await GetRetentionAsync(cancellationToken);
        var coSightings = await _store.GetCoSightingsAmongAsync(byId.Keys.ToList(), now - retention, cancellationToken);
        var inferred = GroupInference.Infer(members, coSightings, now);

        var views = new List<HostileGroupView>();
        var keyByCharacter = new Dictionary<long, long>();
        foreach (var group in inferred)
        {
            var groupActive = group.Members.Select(m => byId[m.CharacterId]).ToList();
            foreach (var m in group.Members) keyByCharacter[m.CharacterId] = group.Key;
            views.Add(BuildGroupView(group, groupActive, now));
        }

        lock (_gate)
        {
            _groupKeyByCharacterId = keyByCharacter;
        }

        Volatile.Write(ref _groups, views.OrderByDescending(v => v.MaxScore).ThenByDescending(v => v.LastSighting.TimestampUtc).ToList());
        RaiseChanged();
    }

    internal HostileGroupView BuildGroupView(InferredGroup group, IReadOnlyList<TrackedHostile> active, DateTime now)
    {
        var trail = CollapseTrail(active.SelectMany(h => h.RecentSightings).ToList());
        var last = trail.Count > 0 ? trail[^1] : active.Select(h => h.LastSighting).MaxBy(s => s.TimestampUtc)!;
        var reportedRecently = active.SelectMany(h => h.RecentSightings)
            .Where(s => now - s.TimestampUtc <= GroupSizeWindow)
            .Select(s => s.ReportedCount)
            .DefaultIfEmpty(0)
            .Max();
        var estimated = Math.Max(group.Members.Count, reportedRecently);

        static long? Mode(IEnumerable<long?> values) => values.Where(v => v is > 0)
            .GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        var doctrine = active.SelectMany(h => h.RecentSightings)
            .Where(s => s.ShipTypeId is > 0)
            .GroupBy(s => (s.Name, s.ShipTypeId!.Value)).Select(g => g.Key.Value)
            .Concat(active.Where(h => h.RecentSightings.All(s => s.ShipTypeId is null) && h.Profile?.TopShips.Count > 0)
                .Select(h => (int)h.Profile!.TopShips[0].Id))
            .GroupBy(id => id)
            .Select(g => (ShipTypeId: g.Key, Count: g.Count()))
            .OrderByDescending(x => x.Count)
            .Take(5)
            .ToList();
        var scored = active.Where(h => h.Profile is not null).ToList();
        var top = scored.MaxBy(h => h.Profile!.Score) ?? active[0];
        var maxScore = scored.Count == 0 ? 0 : scored.Max(h => h.Profile!.Score);
        return new HostileGroupView
        {
            Key = group.Key,
            Name = estimated > 1 ? $"{top.Name} +{estimated - 1}" : top.Name,
            ActiveMembers = active.OrderByDescending(h => h.Profile?.Score ?? -1).ToList(),
            AllMembers = group.Members,
            EstimatedSize = estimated,
            DominantCorporationId = Mode(group.Members.Select(m => (long?)m.CorporationId)),
            DominantAllianceId = Mode(group.Members.Select(m => m.AllianceId)),
            Doctrine = doctrine,
            MaxScore = maxScore,
            Level = scored.Count == 0 ? ThreatLevel.Unknown : ThreatScoreCalculator.LevelFor(maxScore),
            Archetypes = scored.Aggregate(ThreatArchetype.None, (acc, h) => acc | h.Profile!.Archetypes),
            Cohesion = group.Cohesion,
            LastSighting = last,
            Movement = MovementAnalysis.Summarize(trail, _jumpGraph),
            Trail = trail
        };
    }

    /// <summary>Merges sightings of several pilots into one time-ordered list, one entry per report.</summary>
    internal static List<HostileSighting> CollapseTrail(IEnumerable<HostileSighting> sightings) =>
        sightings
            .GroupBy(s => (s.ReportKey, s.SystemId))
            .Select(g => g.First())
            .OrderBy(s => s.TimestampUtc)
            .ToList();

    private void RaiseChanged()
    {
        if (Interlocked.Exchange(ref _changedPending, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            await Task.Delay(ChangedThrottle);
            Interlocked.Exchange(ref _changedPending, 0);
            try
            {
                Changed?.Invoke(this, EventArgs.Empty);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "Hostile tracker Changed handler failed.");
            }
        });
    }
}
