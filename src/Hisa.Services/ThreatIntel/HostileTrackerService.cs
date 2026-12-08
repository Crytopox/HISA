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
    private static readonly TimeSpan AloneWindow = TimeSpan.FromHours(6);
    private const int ActiveSizeJumps = 3;
    private readonly IThreatWatchlist? _watchlist;
    private readonly ShipTypeCatalog? _ships;
    private IReadOnlyList<HotDropAnchor> _cynoAnchors = [];
    private Dictionary<string, HashSet<long>> _idsByReportKey = [];
    private readonly HashSet<string> _blackOpsKillmailKeys = [];
    // Everyone on accepted killmails (last 14 days), for fleet rosters and live behaviour evidence.
    private readonly Dictionary<long, List<KillmailParticipant>> _participantsByKillmail = [];
    private readonly Dictionary<long, HashSet<long>> _killmailsByCharacter = [];
    private HashSet<long> _rosterMemberIds = [];
    private IReadOnlyList<HostileGroupView> _units = [];
    private static readonly TimeSpan ParticipantWindow = TimeSpan.FromDays(ThreatClassifier.EvidenceDays);
    private static readonly TimeSpan RosterWindow = TimeSpan.FromHours(24);

    public HostileTrackerService(
        IIntelFeed intelFeed,
        IPilotProfileService profiles,
        IHostileSightingStore store,
        ISdeDatabase sde,
        IEsiPublicClient esi,
        ISettingsService settings,
        ILogger<HostileTrackerService> logger,
        IMapDataService? mapData = null,
        IThreatWatchlist? watchlist = null,
        ShipTypeCatalog? ships = null)
    {
        _mapData = mapData;
        _watchlist = watchlist;
        _ships = ships;
        _intelFeed = intelFeed;
        _profiles = profiles;
        _store = store;
        _sde = sde;
        _esi = esi;
        _settings = settings;
        _logger = logger;
    }

    public event EventHandler? Changed;
    public event EventHandler<TrackedHostile>? SightingRecorded;

    public IReadOnlyList<TrackedHostile> GetActiveHostiles(TimeSpan window)
    {
        var now = DateTime.UtcNow;
        var since = now - window;
        lock (_gate)
        {
            return _recentByName
                .Where(pair => pair.Value.Count > 0 && pair.Value[^1].TimestampUtc >= since)
                .Select(pair => BuildTracked(pair.Key, pair.Value, now))
                .Where(t => !HiddenByCorporation(t))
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
                && BuildTracked(name, list, DateTime.UtcNow) is { } tracked && !HiddenByCorporation(tracked)
                ? tracked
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

    /// <summary>Every hostile unit once: each group, plus each pilot flying outside any group.</summary>
    public IReadOnlyList<HostileGroupView> GetUnits() => Volatile.Read(ref _units);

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
        if (_watchlist is not null) _watchlist.Changed += OnWatchlistChanged;
        return base.StartAsync(cancellationToken);
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _intelFeed.ReportReceived -= OnReportReceived;
        _profiles.ProfileUpdated -= OnProfileUpdated;
        if (_watchlist is not null) _watchlist.Changed -= OnWatchlistChanged;
        await base.StopAsync(cancellationToken);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _store.InitializeAsync(stoppingToken);
            if (_watchlist is not null) await _watchlist.LoadAsync(stoppingToken);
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

    private void OnWatchlistChanged(object? sender, EventArgs e)
    {
        Interlocked.Exchange(ref _groupsDirty, 1);
        RaiseChanged();
    }

    /// <summary>The pilot's own entry first, then their corporation's.</summary>
    private ThreatWatchEntry? Watch(string? name, long? characterId, long? corporationId = null) =>
        _watchlist?.Find(name, characterId) ?? (corporationId is > 0 ? _watchlist?.FindCorporation(corporationId) : null);

    private bool IsIgnored(string? name, long? characterId, long? corporationId = null) =>
        Watch(name, characterId, corporationId)?.Mode == ThreatWatchMode.Ignore;

    private bool IsPriority(string? name, long? characterId, long? corporationId = null) =>
        Watch(name, characterId, corporationId)?.Mode == ThreatWatchMode.Priority;

    /// <summary>Members of an ignored corporation (friendlies) are dropped once their profile says which corp they're in.</summary>
    private bool HiddenByCorporation(TrackedHostile hostile) =>
        hostile.Profile is { CorporationId: > 0 } p && IsIgnored(hostile.Name, hostile.CharacterId, p.CorporationId);

    internal async Task RecordAsync(IntelChatReport report, CancellationToken cancellationToken)
    {
        List<HostileSighting> sightings;
        List<HostileCoSighting> coSightings;
        List<KillmailParticipant> participants = [];
        if (report.Killmail is null) (sightings, coSightings) = BuildIntelSightings(report);
        else (sightings, coSightings, participants) = BuildKillmailSightings(report);

        if (participants.Count > 0)
        {
            await _store.AddParticipantsAsync(participants, cancellationToken);
            lock (_gate) AddParticipants(participants, DateTime.UtcNow);
            Interlocked.Exchange(ref _groupsDirty, 1);
        }

        if (sightings.Count == 0)
        {
            if (participants.Count > 0) RaiseChanged();
            return;
        }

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
            if (Watch(sighting.Name, sighting.CharacterId) is { } entry && entry.CharacterId is null)
            {
                _watchlist!.LearnCharacterId(sighting.Name, sighting.CharacterId!.Value);
            }

            // Intel names are what people are actively reporting: profile them first.
            _profiles.RequestProfile(sighting.CharacterId!.Value, sighting.Name,
                priority: sighting.Source == HostileSightingSource.Intel || IsPriority(sighting.Name, sighting.CharacterId) ? 10 : 5);
        }

        RaiseChanged();

        var recorded = SightingRecorded;
        if (recorded is null) return;
        List<TrackedHostile> pilots;
        lock (_gate)
        {
            var now = DateTime.UtcNow;
            pilots = sightings.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(n => _recentByName.TryGetValue(n, out var l) && l.Count > 0)
                .Select(n => BuildTracked(n, _recentByName[n], now))
                .Where(t => !HiddenByCorporation(t))
                .ToList();
        }

        foreach (var pilot in pilots)
        {
            try
            {
                recorded(this, pilot);
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "SightingRecorded handler failed.");
            }
        }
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
            long? characterId = report.ReportedHostileCharacterIds.TryGetValue(name, out var id) ? id : null;
            if (IsIgnored(name, characterId)) continue;
            sightings.Add(new HostileSighting
            {
                CharacterId = characterId,
                Reporter = string.IsNullOrWhiteSpace(report.ReporterName) ? null : report.ReporterName,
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
    internal (List<HostileSighting>, List<HostileCoSighting>, List<KillmailParticipant>) BuildKillmailSightings(IntelChatReport report)
    {
        var killmail = report.Killmail!;
        var sightings = new List<HostileSighting>();
        if (report.Systems.Count == 0) return (sightings, [], []);
        var systemName = report.Systems[0];
        var systemId = ResolveSystemId(systemName);
        if (systemId is null) return (sightings, [], []);

        var attackers = killmail.Attackers.Where(a => a.CharacterId is > 0).ToList();
        bool involvesTracked;
        bool involvesRoster;
        lock (_gate)
        {
            involvesTracked = attackers.Any(a => IsTracked(a.CharacterId!.Value))
                || (killmail.VictimCharacterId is { } victim && IsTracked(victim));
            // A known fleet's pilots (seen on its earlier mails): their kills grow the roster, their deaths shrink it.
            involvesRoster = attackers.Any(a => _rosterMemberIds.Contains(a.CharacterId!.Value))
                || (killmail.VictimCharacterId is { } rosterVictim && _rosterMemberIds.Contains(rosterVictim));
        }

        // Watchlisted pilots are recorded from any killmail, even before intel has reported them.
        involvesTracked = involvesTracked
            || attackers.Any(a => IsPriority(a.Name, a.CharacterId, a.CorporationId))
            || (killmail.VictimCharacterId is { } watchedVictim && IsPriority(killmail.VictimName, watchedVictim, killmail.VictimCorporationId));
        if (!involvesTracked && !involvesRoster) return (sightings, [], []);
        var participants = attackers.Select(a => new KillmailParticipant(killmail.KillmailId, a.CharacterId!.Value,
                string.IsNullOrWhiteSpace(a.Name) ? null : a.Name, a.CorporationId > 0 ? a.CorporationId : null, a.AllianceId,
                a.ShipTypeId, false, systemId.Value, report.TimestampUtc))
            .DistinctBy(p => p.CharacterId)
            .ToList();
        if (killmail.VictimCharacterId is { } victimParticipant)
        {
            participants.RemoveAll(p => p.CharacterId == victimParticipant);
            participants.Add(new KillmailParticipant(killmail.KillmailId, victimParticipant,
                string.IsNullOrWhiteSpace(killmail.VictimName) ? null : killmail.VictimName, killmail.VictimCorporationId > 0 ? killmail.VictimCorporationId : null,
                killmail.VictimAllianceId, killmail.VictimShipTypeId, true, systemId.Value, report.TimestampUtc));
        }

        if (!involvesTracked) return (sightings, [], participants);
        var key = $"km:{killmail.KillmailId}";
        if (_ships is not null && attackers.Any(a => a.ShipTypeId is { } t && _ships.GroupOf(t) == EveShipGroups.BlackOps))
        {
            lock (_gate)
            {
                if (_blackOpsKillmailKeys.Count > 5000) _blackOpsKillmailKeys.Clear();
                _blackOpsKillmailKeys.Add(key);
            }
        }
        // Only pilots we already follow, watchlisted ones, and the few that matter on the mail (final blow, Black Ops,
        // capitals, the likely cyno). Everyone else is just the headcount in ReportedCount.
        var recorded = new List<(IntelKillmailAttacker Attacker, string? Role)>();
        var known = new HashSet<long>();
        lock (_gate)
        {
            foreach (var attacker in attackers)
            {
                var aid = (long)attacker.CharacterId!.Value;
                if (IsTracked(aid) || IsPriority(attacker.Name, aid, attacker.CorporationId))
                {
                    if (known.Add(aid)) recorded.Add((attacker, null));
                }
            }
        }

        var ignored = attackers.Where(a => IsIgnored(a.Name, a.CharacterId, a.CorporationId)).Select(a => (long)a.CharacterId!.Value);
        var exclude = new HashSet<long>(known.Concat(ignored));
        foreach (var pick in KillmailRelevance.Pick(attackers, t => _ships?.GroupOf(t), exclude))
        {
            recorded.Add((pick.Attacker, pick.Role));
        }

        int Allied(IntelKillmailAttacker a) => a.AllianceId is > 0
            ? killmail.Attackers.Count(o => o.AllianceId == a.AllianceId)
            : a.CorporationId > 0 ? killmail.Attackers.Count(o => o.CorporationId == a.CorporationId) : 0;

        foreach (var (attacker, role) in recorded)
        {
            var id = (long)attacker.CharacterId!.Value;
            if (IsIgnored(attacker.Name, id, attacker.CorporationId)) continue;
            var allied = Allied(attacker);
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
                KillmailId = killmail.KillmailId,
                KillmailRole = role,
                AlliedCount = allied > 0 ? allied : null
            });
        }

        // Pilots link only to their own side of the mail: a third party on the same kill isn't their gang.
        var coSightings = PairWithGang(sightings, attackers, report.TimestampUtc);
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

        return (sightings, coSightings, participants);
    }

    /// <summary>The attacker's side of a mail: same alliance, or same corp when they have none.</summary>
    private static long AllyKey(IntelKillmailAttacker a) => a.AllianceId is > 0 ? a.AllianceId.Value : -(long)Math.Max(a.CorporationId, 0);

    /// <summary>Recorded pilots paired with their allies on the mail (capped), so "flew with" knows their gang.</summary>
    private static List<HostileCoSighting> PairWithGang(List<HostileSighting> recorded, IReadOnlyList<IntelKillmailAttacker> attackers,
        DateTime timestampUtc)
    {
        const int MaxPairsPerPilot = 100;
        var sideById = attackers.GroupBy(a => (long)a.CharacterId!.Value).ToDictionary(g => g.Key, g => AllyKey(g.First()));
        var pairs = new List<HostileCoSighting>();
        var seen = new HashSet<(long, long)>();
        foreach (var id in recorded.Where(s => s.CharacterId is not null).Select(s => s.CharacterId!.Value).Distinct())
        {
            if (!sideById.TryGetValue(id, out var side)) continue;
            // No affiliation known at all: fall back to the whole mail rather than pairing with nobody.
            var gangIds = sideById.Where(p => side == 0 || p.Value == side).Select(p => p.Key);
            foreach (var other in gangIds.Where(o => o != id).Take(MaxPairsPerPilot))
            {
                if (seen.Add(id < other ? (id, other) : (other, id)))
                {
                    pairs.Add(new HostileCoSighting(id, other, timestampUtc, HostileSightingSource.Killmail));
                }
            }
        }

        return pairs;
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
        var watch = Watch(name, characterId, profile?.CorporationId);
        if (watch?.Mode == ThreatWatchMode.Ignore) watch = null;
        long? groupKey = characterId is { } cid0 && _groupKeyByCharacterId.TryGetValue(cid0, out var gk) ? gk : null;
        if (profile is not null && characterId is { } liveId && _ships is not null)
        {
            // Killmails HISA saw itself are the freshest evidence of what they do.
            var (live, liveReasons) = LiveEvidence.For(liveId, ParticipationsOf(liveId), t => _ships.GroupOf(t), now);
            if (live != ThreatArchetype.None)
            {
                // Seen live is the strongest evidence there is.
                var strength = new Dictionary<ThreatArchetype, double>(profile.ArchetypeStrength);
                foreach (var tag in Enum.GetValues<ThreatArchetype>().Where(a => a != ThreatArchetype.None && (live & a) == a)) strength[tag] = 1.0;
                profile = profile with
                {
                    Archetypes = profile.Archetypes | live,
                    ArchetypeStrength = strength,
                    Signals = (live & ~profile.Archetypes) != 0 ? [.. liveReasons, .. profile.Signals] : profile.Signals
                };
            }
        }

        var suspect = profile is null ? null : DetectCynoSuspect(profile, list, now);
        var situation = BuildSituation(list, groupKey, watch, suspect, now);
        if (profile is not null)
        {
            profile = WithScore(profile, _profiles.Rescore(profile, situation, now));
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
            GroupKey = groupKey,
            Watch = watch,
            CynoSuspect = suspect,
            Camp = situation.Camp,
            ObservedGroupSize = situation.ObservedGroupSize,
            InCapital = situation.ConfirmedShipGroupId is { } hull && EveShipGroups.Capitals.Contains(hull)
        };
    }

    /// <summary>Character tags that describe one pilot, never a fleet.</summary>
    private const ThreatArchetype PersonalOnly = ThreatArchetype.NewCharacter | ThreatArchetype.Pve | ThreatArchetype.Inactive;

    /// <summary>
    /// A fleet carries a tag only when 2+ members (or a quarter of them) have it, so one dropper tagging along doesn't
    /// label the whole fleet. Tags held by fewer are listed as notes instead.
    /// </summary>
    internal static (ThreatArchetype Archetypes, IReadOnlyList<string> Notes) GroupArchetypes(
        IReadOnlyList<TrackedHostile> scored, int activeCount, bool solo)
    {
        if (solo) return (scored.Aggregate(ThreatArchetype.None, (acc, h) => acc | h.Profile!.Archetypes), []);
        var archetypes = ThreatArchetype.None;
        var notes = new List<string>();
        foreach (var tag in ThreatClassifier.Ordered(scored.Aggregate(ThreatArchetype.None, (acc, h) => acc | h.Profile!.Archetypes)))
        {
            if ((tag & PersonalOnly) != 0) continue;
            var holders = scored.Where(h => (h.Profile!.Archetypes & tag) != 0).Select(h => h.Name).ToList();
            if (holders.Count >= 2 || holders.Count >= activeCount * 0.25)
            {
                archetypes |= tag;
            }
            else if ((tag & ThreatClassifier.DisplayArchetypes) != 0)
            {
                notes.Add($"{holders.Count} member tagged {ThreatClassifier.Describe(tag)}: {string.Join(", ", holders)}");
            }
        }

        return (archetypes, notes);
    }

    private static PilotThreatProfile WithScore(PilotThreatProfile p, ThreatScoreResult score) => p with
    {
        Score = score.Score,
        Confidence = score.Confidence,
        Level = score.Level,
        Reasons = score.Reasons
    };

    /// <summary>What recent intel and killmails say about a pilot: group size, corroboration, seen alone, ship.</summary>
    internal ThreatSituation BuildSituation(IReadOnlyList<HostileSighting> list, long? groupKey, ThreatWatchEntry? watch,
        CynoSuspicion? suspect, DateTime now)
    {
        var recent = list.Where(s => now - s.TimestampUtc <= GroupSizeWindow).ToList();
        var intel = recent.Where(s => s.Source == HostileSightingSource.Intel).ToList();
        var killmails = recent.Where(s => s.Source == HostileSightingSource.Killmail && !s.IsVictim).ToList();

        var group = groupKey is { } key ? GetGroups().FirstOrDefault(g => g.Key == key) : null;
        var groupRecent = group is not null && now - group.LastSighting.TimestampUtc <= GroupSizeWindow;

        // Size evidence: their own reports (allied count on killmails), plus group members actually seen with them.
        // Other members' report counts don't count: one member's big killmail isn't this pilot's gang.
        var evidence = recent.Where(s => !s.IsVictim).Select(s => (Count: s.GangSize, s.TimestampUtc)).ToList();
        if (groupRecent && group!.TogetherNow > 1) evidence.Add((group.TogetherNow, group.LastSighting.TimestampUtc));
        // The fleet's killmail roster, after losses: who is really still flying with them.
        var rosterStrength = groupRecent && group!.Roster is { LastMailUtc: { } rosterMail } roster ? (Strength: roster.StrengthNow, At: rosterMail) : (Strength: 0, At: now);
        if (rosterStrength.Strength > 1) evidence.Add((rosterStrength.Strength, rosterStrength.At));
        var biggest = evidence.Where(e => e.Count > 0).OrderByDescending(e => e.Count).ThenByDescending(e => e.TimestampUtc)
            .Select(e => ((int Count, DateTime TimestampUtc)?)e).FirstOrDefault();
        var observed = Math.Max(1, biggest?.Count ?? 1);
        var freshness = biggest is { } b ? ThreatScoreCalculator.Freshness(now - b.TimestampUtc) : 1;
        var historic = list.Where(s => !s.IsVictim).Select(s => (Count: s.GangSize, s.TimestampUtc)).DefaultIfEmpty((Count: 0, TimestampUtc: now))
            .MaxBy(e => e.Count);

        // Counts backed by more than one voice: a killmail, two different reporters, or the inferred group itself.
        var byReporter = intel.GroupBy(s => s.Reporter ?? s.ReportKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Max(s => s.ReportedCount)).OrderByDescending(c => c).ToList();
        var corroboratedSize = Math.Max(
            killmails.Select(s => s.GangSize).DefaultIfEmpty(0).Max(),
            byReporter.Count >= 2 ? byReporter[1] : 0);
        if (groupRecent) corroboratedSize = Math.Max(corroboratedSize, Math.Max(group!.TogetherNow, rosterStrength.Strength));

        var aloneWindow = list.Where(s => now - s.TimestampUtc <= AloneWindow && !s.IsVictim)
            .GroupBy(s => s.ReportKey).Select(g => g.Max(s => s.GangSize)).ToList();
        // Only a recent hull, from their latest ship-bearing report, says what they are flying now.
        var shipSighting = list.LastOrDefault(s => s.ShipTypeId is not null);
        var lastShip = shipSighting is not null && now - shipSighting.TimestampUtc <= TimeSpan.FromMinutes(45)
            ? shipSighting.ShipTypeId
            : null;
        return new ThreatSituation
        {
            ObservedGroupSize = observed,
            GroupCorroborated = corroboratedSize >= Math.Max(2, observed * 0.6),
            IndependentReports = byReporter.Count + killmails.Select(s => s.ReportKey).Distinct().Count(),
            SeenOnKillmail = killmails.Count > 0,
            AloneSightings = aloneWindow.Count(c => c <= 2),
            GroupSightings = aloneWindow.Count(c => c >= 3),
            ConfirmedShipGroupId = lastShip is { } ship ? _ships?.GroupOf(ship) : null,
            ConfirmedShipName = lastShip is { } shipName ? _intelFeed.GetShipTypeName(shipName) : null,
            BigGunsSeen = HasBigGuns(recent) || (groupRecent && group!.ActiveMembers.Any(m => HasBigGuns(m.RecentSightings
                .Where(s => now - s.TimestampUtc <= GroupSizeWindow)))),
            ObservedKillsLast3Hours = list.Count(s => s.Source == HostileSightingSource.Killmail && !s.IsVictim
                                                      && now - s.TimestampUtc <= TimeSpan.FromHours(3)),
            Watch = watch,
            CynoSuspect = suspect,
            Camp = MovementAnalysis.DetectCamp(list, now),
            SizeFreshness = freshness,
            LastSeenMinutes = list.Count == 0 ? 0 : Math.Max(0, (now - list[^1].TimestampUtc).TotalMinutes),
            HistoricGroupSize = historic.Count,
            HistoricGroupHoursAgo = historic.Count > 0 ? (now - historic.TimestampUtc).TotalHours : null
        };
    }

    /// <summary>Black Ops or capital hulls among these sightings.</summary>
    private bool HasBigGuns(IEnumerable<HostileSighting> sightings) =>
        _ships is not null && sightings.Any(s => s.ShipTypeId is { } t && _ships.GroupOf(t) is { } g
                                                 && (g == EveShipGroups.BlackOps || EveShipGroups.Capitals.Contains(g)));

    private CynoSuspicion? DetectCynoSuspect(PilotThreatProfile profile, IReadOnlyList<HostileSighting> list, DateTime now)
    {
        // Caller holds _gate.
        if (!CynoAltDetector.IsCandidate(profile, now) || list.Count == 0) return null;
        var keys = list.Select(s => s.ReportKey).ToHashSet();
        if (keys.Overlaps(_blackOpsKillmailKeys))
        {
            var groupName = _groupKeyByCharacterId.TryGetValue(profile.CharacterId, out var gk)
                ? GetGroups().FirstOrDefault(g => g.Key == gk)?.Name
                : null;
            return new CynoSuspicion(groupName ?? "a Black Ops gang", gk == 0 ? null : gk, CynoSuspicionStrength.Strong,
                ["on a killmail with Black Ops attackers", $"{profile.ShipsDestroyed} career kills"]);
        }

        var coSighted = new HashSet<long>();
        foreach (var key in keys)
        {
            if (_idsByReportKey.TryGetValue(key, out var ids)) coSighted.UnionWith(ids);
        }

        coSighted.Remove(profile.CharacterId);
        return CynoAltDetector.Evaluate(profile, list[^1], coSighted, _cynoAnchors, _jumpGraph, now);
    }

    private void AddParticipants(IEnumerable<KillmailParticipant> participants, DateTime now)
    {
        // Caller holds _gate.
        foreach (var p in participants)
        {
            if (!_participantsByKillmail.TryGetValue(p.KillmailId, out var list)) _participantsByKillmail[p.KillmailId] = list = [];
            if (list.Any(x => x.CharacterId == p.CharacterId)) continue;
            list.Add(p);
            (_killmailsByCharacter.TryGetValue(p.CharacterId, out var set) ? set : _killmailsByCharacter[p.CharacterId] = []).Add(p.KillmailId);
        }

        var cutoff = now - ParticipantWindow;
        foreach (var (id, list) in _participantsByKillmail.Where(kv => kv.Value.Count > 0 && kv.Value[0].TimestampUtc < cutoff).ToList())
        {
            _participantsByKillmail.Remove(id);
            foreach (var p in list)
            {
                if (_killmailsByCharacter.TryGetValue(p.CharacterId, out var set) && set.Remove(id) && set.Count == 0)
                    _killmailsByCharacter.Remove(p.CharacterId);
            }
        }
    }

    /// <summary>All participants of every accepted killmail this pilot was on. Caller holds _gate.</summary>
    private List<KillmailParticipant> ParticipationsOf(long characterId) =>
        _killmailsByCharacter.TryGetValue(characterId, out var mails)
            ? mails.Where(_participantsByKillmail.ContainsKey).SelectMany(m => _participantsByKillmail[m]).ToList()
            : [];

    private void TrimMemory(DateTime now)
    {
        // Caller holds _gate.
        var cutoff = now - MemoryWindow;
        foreach (var name in _recentByName.Where(p => p.Value.Count == 0 || p.Value[^1].TimestampUtc < cutoff).Select(p => p.Key).ToList())
        {
            _recentByName.Remove(name);
        }
    }

    internal async Task WarmFromStoreAsync(CancellationToken cancellationToken)
    {
        var loaded = await _store.GetSightingsSinceAsync(DateTime.UtcNow - MemoryWindow, 5000, cancellationToken);
        // Older builds recorded every attacker on a killmail. Leave those rows in the store, but don't bring back pilots
        // who were only ever an anonymous name on a mail.
        var recent = loaded.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Any(s => s.Source == HostileSightingSource.Intel || s.IsVictim || s.KillmailRole is not null)
                        || Watch(g.Key, g.Select(s => s.CharacterId).FirstOrDefault(c => c is not null)) is { Mode: ThreatWatchMode.Priority })
            .SelectMany(g => g)
            .ToList();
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

        var participants = await _store.GetParticipantsSinceAsync(DateTime.UtcNow - ParticipantWindow, 100_000, cancellationToken);
        lock (_gate) AddParticipants(participants, DateTime.UtcNow);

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

        List<KillmailParticipant> recentParticipants;
        lock (_gate)
        {
            recentParticipants = _participantsByKillmail.Values.Where(l => l.Count > 0 && now - l[0].TimestampUtc <= RosterWindow)
                .SelectMany(l => l).ToList();
        }

        // Intel sightings can also bring a lost pilot back (seen again after reshipping).
        var lastIntelById = active.ToDictionary(h => h.CharacterId!.Value,
            h => h.RecentSightings.Where(s => s.Source == HostileSightingSource.Intel).Select(s => s.TimestampUtc).DefaultIfEmpty(DateTime.MinValue).Max());

        var views = new List<HostileGroupView>();
        var keyByCharacter = new Dictionary<long, long>();
        var rosterIds = new HashSet<long>();
        foreach (var group in inferred)
        {
            var groupActive = group.Members.Select(m => byId[m.CharacterId]).ToList();
            foreach (var m in group.Members) keyByCharacter[m.CharacterId] = group.Key;
            var memberIds = group.Members.Select(m => m.CharacterId).ToHashSet();
            var intelSeen = lastIntelById.Where(kv => memberIds.Contains(kv.Key) && kv.Value > DateTime.MinValue).ToDictionary();
            var groupMails = recentParticipants.Where(p => memberIds.Contains(p.CharacterId)).Select(p => p.KillmailId).ToHashSet();
            var roster = FleetRoster.Build(recentParticipants.Where(p => groupMails.Contains(p.KillmailId)).ToList(), memberIds, intelSeen, now);
            if (roster is not null)
            {
                // Second pass: mails involving anyone on the roster (e.g. an untracked member dying elsewhere).
                var onRoster = roster.Members.Select(m => m.CharacterId).ToHashSet();
                var rosterMails = recentParticipants.Where(p => onRoster.Contains(p.CharacterId)).Select(p => p.KillmailId).ToHashSet();
                if (rosterMails.Count > groupMails.Count)
                    roster = FleetRoster.Build(recentParticipants.Where(p => rosterMails.Contains(p.KillmailId)).ToList(), memberIds, intelSeen, now);
            }

            if (roster is not null)
            {
                roster = WithRosterNames(roster);
                foreach (var m in roster.Members.Where(m => m.Status != RosterStatus.Gone)) rosterIds.Add(m.CharacterId);
            }

            views.Add(BuildGroupView(group, groupActive, now, roster));
        }

        // Every pilot outside a group is a unit of its own, so the units list tracks each hostile exactly once.
        var units = new List<HostileGroupView>(views);
        foreach (var solo in GetActiveHostiles(GroupActiveWindow).Where(h => h.CharacterId is not { } sid || !keyByCharacter.ContainsKey(sid)))
        {
            var member = new GroupMember(solo.CharacterId ?? 0, solo.Name, solo.Profile?.CorporationId ?? 0, solo.Profile?.AllianceId);
            units.Add(BuildGroupView(new InferredGroup { Key = solo.CharacterId ?? 0, Members = [member] }, [solo], now, null, solo: true));
        }

        // Hot-drop anchors for cyno-alt spotting: dropper groups, and dropper pilots flying outside any group.
        var anchors = new List<HotDropAnchor>();
        foreach (var view in views.Where(v => v.ActiveMembers.Any(m => CynoAltDetector.IsDropper(m.Profile))))
        {
            anchors.Add(new HotDropAnchor(view.Name, view.Key,
                view.AllMembers.Select(m => m.CharacterId).ToHashSet(),
                view.AllMembers.Where(m => m.CorporationId >= 2_000_000).Select(m => m.CorporationId).ToHashSet(),
                view.AllMembers.Where(m => m.AllianceId is not null).Select(m => m.AllianceId!.Value).ToHashSet(),
                view.LastSighting));
        }

        foreach (var pilot in byId.Values.Where(h => CynoAltDetector.IsDropper(h.Profile) && !keyByCharacter.ContainsKey(h.CharacterId!.Value)))
        {
            var p = pilot.Profile!;
            anchors.Add(new HotDropAnchor(pilot.Name, null, new HashSet<long> { p.CharacterId },
                p.CorporationId >= 2_000_000 ? new HashSet<long> { p.CorporationId } : [],
                p.AllianceId is { } a ? new HashSet<long> { a } : [],
                pilot.LastSighting));
        }

        var idsByKey = new Dictionary<string, HashSet<long>>();
        foreach (var hostile in active)
        {
            foreach (var sighting in hostile.RecentSightings)
            {
                if (sighting.CharacterId is not { } sid) continue;
                (idsByKey.TryGetValue(sighting.ReportKey, out var set) ? set : idsByKey[sighting.ReportKey] = []).Add(sid);
            }
        }

        lock (_gate)
        {
            _groupKeyByCharacterId = keyByCharacter;
            _cynoAnchors = anchors;
            _idsByReportKey = idsByKey;
            _rosterMemberIds = rosterIds;
        }

        Volatile.Write(ref _groups, views.OrderByDescending(v => v.MaxScore).ThenByDescending(v => v.LastSighting.TimestampUtc).ToList());
        Volatile.Write(ref _units, units.OrderByDescending(v => v.MaxScore).ThenByDescending(v => v.LastSighting.TimestampUtc).ToList());
        RaiseChanged();
    }

    private RosterView WithRosterNames(RosterView roster)
    {
        lock (_gate)
        {
            return new RosterView
            {
                Members = roster.Members.Select(m => m.Name is null && _nameById.TryGetValue(m.CharacterId, out var n) ? m with { Name = n } : m).ToList(),
                LastMailTotal = roster.LastMailTotal,
                LastMailKnown = roster.LastMailKnown,
                LastMailUtc = roster.LastMailUtc,
                KillmailCount = roster.KillmailCount
            };
        }
    }

    internal HostileGroupView BuildGroupView(InferredGroup group, IReadOnlyList<TrackedHostile> active, DateTime now,
        RosterView? roster = null, bool solo = false)
    {
        var trail = CollapseTrail(active.SelectMany(h => h.RecentSightings).ToList());
        var last = trail.Count > 0 ? trail[^1] : active.Select(h => h.LastSighting).MaxBy(s => s.TimestampUtc)!;
        var camp = MovementAnalysis.DetectCamp(trail, now);
        var reportedRecently = active.SelectMany(h => h.RecentSightings)
            .Where(s => now - s.TimestampUtc <= GroupSizeWindow)
            .Select(s => s.GangSize)
            .DefaultIfEmpty(0)
            .Max();
        // Only fresh reports where the group is now count towards its current size. With a killmail roster, the roster
        // (which subtracts losses) stands in for the raw killmail headcounts.
        var reportedHere = active.SelectMany(h => h.RecentSightings)
            .Where(s => !s.IsVictim && s.SystemId == last.SystemId && now - s.TimestampUtc <= TimeSpan.FromMinutes(30)
                        && (roster is null || s.Source == HostileSightingSource.Intel))
            .Select(s => s.GangSize)
            .DefaultIfEmpty(0)
            .Max();
        var estimated = Math.Max(group.Members.Count, reportedRecently);
        // Who is actually together right now: members seen in the last 2h near the group's last system.
        var togetherNow = active.Count(h => now - h.LastSighting.TimestampUtc <= GroupSizeWindow && !h.LastSighting.IsVictim
            && (h.LastSighting.SystemId == last.SystemId
                || _jumpGraph.Distance(h.LastSighting.SystemId, last.SystemId, ActiveSizeJumps) is not null));
        var rosterStrength = roster is { LastMailUtc: { } rosterMail } && now - rosterMail <= GroupSizeWindow ? roster.StrengthNow : 0;
        var activeSize = Math.Max(1, Math.Max(Math.Max(togetherNow, reportedHere), rosterStrength));
        var capitalsNow = active.Count(h => h.InCapital);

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
        var (archetypes, memberTagNotes) = GroupArchetypes(scored, active.Count, solo);

        var groupScore = 0;
        if (scored.Count > 0)
        {
            var strongest = scored.MaxBy(h => h.Profile!.CapabilityScore)!;
            var capability = new ThreatScoreResult(strongest.Profile!.CapabilityScore, scored.Max(h => h.Profile!.Confidence),
                ThreatScoreCalculator.LevelFor(strongest.Profile.CapabilityScore), [$"strongest member {strongest.Name}"]);
            var recentSightings = active.SelectMany(h => h.RecentSightings).Where(s => now - s.TimestampUtc <= GroupSizeWindow).ToList();
            var killmailCounts = recentSightings.Where(s => s.Source == HostileSightingSource.Killmail && !s.IsVictim).ToList();
            var reporters = recentSightings.Where(s => s.Source == HostileSightingSource.Intel)
                .Select(s => s.Reporter ?? s.ReportKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var corroboratedSize = Math.Max(Math.Max(togetherNow, rosterStrength), roster is not null ? 0
                : killmailCounts.Where(s => s.SystemId == last.SystemId).Select(s => s.GangSize).DefaultIfEmpty(0).Max());
            var situation = new ThreatSituation
            {
                ObservedGroupSize = activeSize,
                GroupCorroborated = corroboratedSize >= Math.Max(2, activeSize * 0.6),
                SizeFreshness = ThreatScoreCalculator.Freshness(now - last.TimestampUtc),
                LastSeenMinutes = Math.Max(0, (now - last.TimestampUtc).TotalMinutes),
                HistoricGroupSize = estimated,
                Camp = camp,
                BigGunsSeen = HasBigGuns(recentSightings),
                IndependentReports = reporters + killmailCounts.Select(s => s.ReportKey).Distinct().Count(),
                SeenOnKillmail = killmailCounts.Count > 0,
                GroupSightings = 1,
                ObservedKillsLast3Hours = killmailCounts.Count(s => now - s.TimestampUtc <= TimeSpan.FromHours(3)),
                Watch = active.Select(h => h.Watch).FirstOrDefault(w => w is not null)
            };
            var killTimes = scored.SelectMany(h => h.Profile!.RecentKillTimesUtc).ToList();
            groupScore = ThreatScoreCalculator.ApplySituation(capability, archetypes, killTimes, situation, now).Score;
        }

        if (solo && active[0].Profile is { } soloProfile)
        {
            // A pilot on their own scores exactly as their row does.
            groupScore = soloProfile.Score;
        }

        return new HostileGroupView
        {
            Key = group.Key,
            UnitKey = solo ? $"p:{active[0].Name}" : $"g:{group.Key}",
            IsSolo = solo,
            CapitalsNow = capitalsNow,
            Roster = roster,
            Name = solo ? active[0].Name : activeSize > 1 ? $"{top.Name} +{activeSize - 1}" : top.Name,
            ActiveMembers = active.OrderByDescending(h => h.Profile?.Score ?? -1).ToList(),
            AllMembers = group.Members,
            EstimatedSize = estimated,
            ActiveSize = activeSize,
            TogetherNow = togetherNow,
            DominantCorporationId = Mode(group.Members.Select(m => (long?)m.CorporationId)),
            DominantAllianceId = Mode(group.Members.Select(m => m.AllianceId)),
            Doctrine = doctrine,
            MaxScore = groupScore,
            Level = scored.Count == 0 ? ThreatLevel.Unknown : ThreatScoreCalculator.LevelFor(groupScore),
            Archetypes = archetypes,
            MemberTagNotes = memberTagNotes,
            Cohesion = group.Cohesion,
            LastSighting = last,
            Movement = MovementAnalysis.Summarize(trail, _jumpGraph),
            Trail = trail,
            Camp = camp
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
