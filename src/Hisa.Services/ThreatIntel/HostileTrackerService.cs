using System.Threading.Channels;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.Standings;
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
    public const int DefaultRetentionDays = ThreatIntelStore.DefaultRetentionDays;
    private static readonly TimeSpan MemoryWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan PruneInterval = TimeSpan.FromHours(1);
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
    private readonly TimeProvider _clock;
    private DateTime UtcNow => _clock.GetUtcNow().UtcDateTime;
    private readonly ShipTypeCatalog? _ships;
    private IReadOnlyList<HotDropAnchor> _cynoAnchors = [];
    private Dictionary<string, HashSet<long>> _idsByReportKey = [];
    private readonly HashSet<string> _blackOpsKillmailKeys = [];
    private readonly IStandingsService? _standings;
    // Everyone on accepted killmails (last 2 days), for fleet rosters and live behaviour evidence.
    private readonly Dictionary<long, List<KillmailParticipant>> _participantsByKillmail = [];
    private readonly Dictionary<long, HashSet<long>> _killmailsByCharacter = [];
    // The same killmails by time, so expiring them only touches the expired ones.
    private readonly PriorityQueue<long, DateTime> _killmailExpiry = new();
    private HashSet<long> _rosterMemberIds = [];
    private IReadOnlyList<HostileGroupView> _units = [];
    /// <summary>
    /// How far back killmail participants (who flew together, seen live) are kept in memory. Older behaviour comes from
    /// each pilot's killboard profile instead.
    /// </summary>
    internal static readonly TimeSpan ParticipantWindow = TimeSpan.FromDays(2);
    /// <summary>Co-sightings older than this don't feed groups: groups are about who flies together now.</summary>
    internal static readonly TimeSpan GroupEvidenceWindow = TimeSpan.FromDays(2);
    private const int WarmParticipantLimit = 20_000;
    private static readonly TimeSpan RosterWindow = TimeSpan.FromHours(24);
    private FleetLinkState _fleetState = FleetLinkState.Empty;
    // Each unit's leader pick from the last pass (kept unless a clearly better one turns up) and this pass's.
    private Dictionary<string, long> _leaderByUnit = [];
    private Dictionary<string, long> _nextLeaderByUnit = [];
    // Each fleet's main-body system from the last pass (it only moves for a clearly bigger part), and this pass's.
    private Dictionary<string, long> _mainSystemByFleet = [];
    private Dictionary<string, long> _nextMainSystemByFleet = [];
    // Last run's merged fleets: each member's fleet (members and roster pilots), for presence on the next run.
    private Dictionary<long, HashSet<long>> _fleetMatesByCharacter = [];
    private readonly object _fleetGate = new();
    internal FleetLinkOptions FleetOptions { get; init; } = FleetLinkOptions.Default;
    /// <summary>What fleet linking carries between runs (replays hand it from one replay time to the next).</summary>
    internal FleetLinkState FleetState
    {
        get { lock (_fleetGate) return _fleetState; }
        set { lock (_fleetGate) _fleetState = value; }
    }

    /// <summary>The last fleet-linking run's pair scores, for diagnostics and tests.</summary>
    internal IReadOnlyList<FleetPairScore> LastFleetPairs { get; private set; } = [];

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
        ShipTypeCatalog? ships = null,
        TimeProvider? clock = null,
        IStandingsService? standings = null)
    {
        _clock = clock ?? TimeProvider.System;
        _standings = standings;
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
        var now = UtcNow;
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
                && BuildTracked(name, list, UtcNow) is { } tracked && !HiddenByCorporation(tracked)
                ? tracked
                : null;
        }
    }

    public Task<IReadOnlyList<HostileSighting>> GetHistoryAsync(long characterId, int limit, CancellationToken cancellationToken = default) =>
        _store.GetCharacterSightingsAsync(characterId, limit, cancellationToken);

    public async Task<IReadOnlyList<HostileCompanion>> GetCompanionsAsync(long characterId, int limit, CancellationToken cancellationToken = default)
    {
        var retention = await GetRetentionAsync(cancellationToken);
        var rows = await _store.GetCompanionsAsync(characterId, UtcNow - retention, limit, cancellationToken);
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
        var sightings = await _store.GetSightingsForCharactersAsync(characterIds, UtcNow - retention, 2000, cancellationToken);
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
        var nextPrune = UtcNow + PruneInterval;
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

            if (UtcNow >= nextPrune)
            {
                nextPrune = UtcNow + PruneInterval;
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
            lock (_gate) AddParticipants(participants, UtcNow);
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

        var reappeared = new List<HostileSighting>();
        lock (_gate)
        {
            foreach (var sighting in sightings)
            {
                if (!_recentByName.TryGetValue(sighting.Name, out var list))
                {
                    _recentByName[sighting.Name] = list = [];
                }

                if (list.Any(s => s.ReportKey == sighting.ReportKey)) continue;
                // Reported again after a gap: a new roam, maybe with a different gang. zKill can say which.
                if (sighting.Source == HostileSightingSource.Intel && sighting.CharacterId is not null && list.Count > 0
                    && sighting.TimestampUtc - list[^1].TimestampUtc >= RoamSessions.Gap)
                {
                    reappeared.Add(sighting);
                }

                list.Add(sighting);
                list.Sort((a, b) => a.TimestampUtc.CompareTo(b.TimestampUtc));
                if (list.Count > RecentSightingsPerPilot) list.RemoveRange(0, list.Count - RecentSightingsPerPilot);
                if (sighting.CharacterId is { } id) _nameById[id] = sighting.Name;
            }

            TrimMemory(UtcNow);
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

        foreach (var sighting in reappeared)
        {
            _profiles.RequestRecentActivity(sighting.CharacterId!.Value, sighting.Name);
        }

        RaiseChanged();

        var recorded = SightingRecorded;
        if (recorded is null) return;
        List<TrackedHostile> pilots;
        lock (_gate)
        {
            var now = UtcNow;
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

    /// <summary>
    /// Intel report keys carry the whole chat line, and every pilot in the report stores one (plus its index entry).
    /// Long keys become a short hash; it only has to tell reports apart.
    /// </summary>
    internal static string CompactReportKey(string key)
    {
        if (key.Length <= 48) return key;
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key));
        return "intel#" + Convert.ToHexString(hash, 0, 12);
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
                ReportKey = CompactReportKey(report.DedupeKey),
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

        // Our own side is never a threat: their kills aren't recorded at all, and friendly pilots on any other mail
        // (a third party, or the victim) are left out of sightings, rosters and groups.
        var standings = _standings?.Current;
        if (standings is not null && KillmailStanding.IsFriendlyKill(killmail, standings)) return (sightings, [], []);
        var attackers = killmail.Attackers
            .Where(a => a.CharacterId is > 0 && standings?.IsFriendly(a.AllianceId) != true)
            .ToList();
        var victimCharacterId = standings?.IsFriendly(killmail.VictimAllianceId) == true ? null : killmail.VictimCharacterId;
        // Friendly fire: the victim's own side, or fleet, on the mail by accident. They weren't with the killers.
        var friendlyFire = FriendlyFireAttackers(killmail, attackers);
        if (friendlyFire.Count > 0) attackers = attackers.Where(a => !friendlyFire.Contains(a.CharacterId!.Value)).ToList();
        bool involvesTracked;
        bool involvesRoster;
        lock (_gate)
        {
            involvesTracked = attackers.Any(a => IsTracked(a.CharacterId!.Value))
                || (victimCharacterId is { } victim && IsTracked(victim));
            // A known fleet's pilots (seen on its earlier mails): their kills grow the roster, their deaths shrink it.
            involvesRoster = attackers.Any(a => _rosterMemberIds.Contains(a.CharacterId!.Value))
                || (victimCharacterId is { } rosterVictim && _rosterMemberIds.Contains(rosterVictim));
        }

        // Watchlisted pilots are recorded from any killmail, even before intel has reported them.
        involvesTracked = involvesTracked
            || attackers.Any(a => IsPriority(a.Name, a.CharacterId, a.CorporationId))
            || (victimCharacterId is { } watchedVictim && IsPriority(killmail.VictimName, watchedVictim, killmail.VictimCorporationId));
        if (!involvesTracked && !involvesRoster) return (sightings, [], []);
        var participants = attackers.Select(a => new KillmailParticipant(killmail.KillmailId, a.CharacterId!.Value,
                string.IsNullOrWhiteSpace(a.Name) ? null : a.Name, a.CorporationId > 0 ? a.CorporationId : null, a.AllianceId,
                a.ShipTypeId, false, systemId.Value, report.TimestampUtc))
            .DistinctBy(p => p.CharacterId)
            .ToList();
        if (victimCharacterId is { } victimParticipant)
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
        if (victimCharacterId is { } victimId)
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

    /// <summary>
    /// Attackers who hit their own side's pilot by accident: the victim's alliance (or corp), the victim's crew or fleet,
    /// or a lone pilot of their side with a sliver of the damage.
    /// </summary>
    internal HashSet<long> FriendlyFireAttackers(IntelKillmailDetails killmail, IReadOnlyList<IntelKillmailAttacker> attackers)
    {
        var result = new HashSet<long>();
        long? victim = killmail.VictimCharacterId;
        HashSet<long>? victimFleet = null;
        long? victimGroup = null;
        if (victim is { } v)
        {
            lock (_gate)
            {
                victimFleet = _fleetMatesByCharacter.GetValueOrDefault(v);
                victimGroup = _groupKeyByCharacterId.TryGetValue(v, out var g) ? g : null;
            }
        }

        var groupKeys = Volatile.Read(ref _groupKeyByCharacterId);
        var total = killmail.Attackers.Sum(a => Math.Max(0, a.DamageDone));
        foreach (var a in attackers)
        {
            var id = (long)a.CharacterId!.Value;
            if (id == victim) continue;
            var side = killmail.Attackers.Count(o => FriendlyFire.SameSide(o.AllianceId, o.CorporationId, a.AllianceId, a.CorporationId));
            if (FriendlyFire.SameSide(a.AllianceId, a.CorporationId, killmail.VictimAllianceId, killmail.VictimCorporationId)
                || victimFleet?.Contains(id) == true
                || (victimGroup is { } vg && groupKeys.TryGetValue(id, out var ag) && ag == vg)
                || FriendlyFire.IsIncidental(a.AllianceId, a.CorporationId, a.DamageDone, total, side, a.FinalBlow))
            {
                result.Add(id);
            }
        }

        return result;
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
        var since = UtcNow - MemoryWindow;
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
        var situation = BuildSituation(list, groupKey, watch, suspect, now, profile?.RecentKills, KnownLossUtc(profile));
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
            GroupSizeSource = situation.SizeSource,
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

    /// <summary>
    /// What intel and killmails say about a pilot right now. Only their current roam counts: an earlier fleet they've
    /// since left (an hour's gap, or a killmail showing a different gang) is context, never score.
    /// </summary>
    internal ThreatSituation BuildSituation(IReadOnlyList<HostileSighting> list, long? groupKey, ThreatWatchEntry? watch,
        CynoSuspicion? suspect, DateTime now, IReadOnlyList<RecentKillActivity>? zkill = null, DateTime? knownLossUtc = null)
    {
        var characterId = list.LastOrDefault(s => s.CharacterId is not null)?.CharacterId;
        var sessions = RoamSessions.Split(RoamEvidenceFor(list, characterId, zkill));
        var session = RoamSessions.Current(sessions, now);
        var previous = RoamSessions.Previous(sessions, now);
        // Who they're with now: only the last two hours count, and nothing from before their latest death (whoever
        // they flew with then, they reshipped since).
        var sizeSince = now - GroupPresence.Window;
        var lastDeath = list.Where(s => s.IsVictim).Select(s => s.TimestampUtc)
            .Concat(zkill?.Where(k => k.IsLoss).Select(k => k.TimeUtc) ?? [])
            .Concat(knownLossUtc is { } known && known <= now ? [known] : [])
            .Select(t => (DateTime?)t).DefaultIfEmpty(null).Max();
        if (lastDeath is { } died && died > sizeSince) sizeSince = died;
        var recent = session is null ? [] : list.Where(s => s.TimestampUtc >= session.StartUtc).ToList();
        var sizeRecent = recent.Where(s => s.TimestampUtc >= sizeSince).ToList();
        var intel = recent.Where(s => s.Source == HostileSightingSource.Intel).ToList();
        var killmails = recent.Where(s => s.Source == HostileSightingSource.Killmail && !s.IsVictim).ToList();

        // Their group counts only while its roam overlaps theirs: if they've started a new roam, they left that fleet.
        var group = groupKey is { } key ? GetGroups().FirstOrDefault(g => g.Key == key) : null;
        var groupRecent = session is not null && group?.Session is { } groupSession && groupSession.EndUtc >= session.StartUtc
                          && groupSession.EndUtc >= sizeSince && list.Count > 0 && !group.SplitOff.ContainsKey(list[^1].Name)
                          && group.ActiveMembers.Any(m => string.Equals(m.Name, list[^1].Name, StringComparison.OrdinalIgnoreCase));

        // Size evidence: their own reports (allied count on killmails), plus group members actually seen with them.
        // With a fleet roster, its strength after losses stands in for the raw killmail headcounts.
        var rosterStrength = groupRecent && group!.Roster is { LastMailUtc: { } rosterMail } roster ? (Strength: roster.StrengthNow, At: rosterMail) : (Strength: 0, At: now);
        var evidence = sizeRecent.Where(s => !s.IsVictim && (rosterStrength.Strength == 0 || s.Source == HostileSightingSource.Intel))
            .Select(s => (Count: s.GangSize, s.TimestampUtc,
                Source: s.Source == HostileSightingSource.Killmail ? $"killmail in {s.SystemName}, {s.GangSize} on their side" : $"intel in {s.SystemName}"))
            .ToList();
        if (session is not null && zkill is not null)
            evidence.AddRange(zkill.Where(k => !k.IsLoss && k.TimeUtc >= session.StartUtc && k.TimeUtc >= sizeSince)
                .Select(k => (Count: k.Allied, TimestampUtc: k.TimeUtc, Source: $"zKill kill, {k.Allied} on their side")));
        if (groupRecent && group!.TogetherNow > 1)
            evidence.Add((group.TogetherNow, group.LastSighting.TimestampUtc, $"{group.Name}: {group.TogetherNow} together"));
        if (rosterStrength.Strength > 1 && rosterStrength.At >= sizeSince)
            evidence.Add((rosterStrength.Strength, rosterStrength.At, $"{group!.Name} roster: {rosterStrength.Strength} active"));
        var biggest = evidence.Where(e => e.Count > 0).OrderByDescending(e => e.Count).ThenByDescending(e => e.TimestampUtc)
            .Select(e => ((int Count, DateTime TimestampUtc, string Source)?)e).FirstOrDefault();
        var observed = Math.Max(1, biggest?.Count ?? 1);
        var sizeSource = biggest is { Count: > 1 } b
            ? $"{b.Source} · {GroupPresence.Describe(now - b.TimestampUtc)} ago"
            : lastDeath is { } deathAt && now - deathAt <= GroupPresence.Window
                ? $"alone since their loss {GroupPresence.Describe(now - deathAt)} ago"
                : "no one seen with them in the last 2h";
        // Still together? Fades from the roam's latest evidence; a new report or killmail in the roam refreshes it.
        var freshness = session is null ? 0 : RoamSessions.Confidence(now - session.EndUtc);

        // Counts backed by more than one voice: a killmail, two different reporters, or the inferred group itself.
        var byReporter = intel.GroupBy(s => s.Reporter ?? s.ReportKey, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.Max(s => s.ReportedCount)).OrderByDescending(c => c).ToList();
        var corroboratedSize = Math.Max(
            killmails.Select(s => s.GangSize).DefaultIfEmpty(0).Max(),
            byReporter.Count >= 2 ? byReporter[1] : 0);
        if (groupRecent) corroboratedSize = Math.Max(corroboratedSize, Math.Max(group!.TogetherNow, rosterStrength.Strength));

        var aloneWindow = recent.Where(s => !s.IsVictim)
            .GroupBy(s => s.ReportKey).Select(g => g.Max(s => s.GangSize)).ToList();
        // Only a recent hull, from their latest ship-bearing report, says what they are flying now.
        var shipSighting = list.LastOrDefault(s => s.ShipTypeId is not null);
        var lastShip = shipSighting is not null && now - shipSighting.TimestampUtc <= TimeSpan.FromMinutes(45)
            ? shipSighting.ShipTypeId
            : null;
        return new ThreatSituation
        {
            ObservedGroupSize = observed,
            SizeSource = sizeSource,
            GroupCorroborated = corroboratedSize >= Math.Max(2, observed * 0.6),
            IndependentReports = byReporter.Count + killmails.Select(s => s.ReportKey).Distinct().Count(),
            SeenOnKillmail = killmails.Count > 0,
            AloneSightings = aloneWindow.Count(c => c <= 2),
            GroupSightings = aloneWindow.Count(c => c >= 3),
            ConfirmedShipGroupId = lastShip is { } ship ? _ships?.GroupOf(ship) : null,
            ConfirmedShipName = lastShip is { } shipName ? _intelFeed.GetShipTypeName(shipName) : null,
            BigGunsSeen = HasBigGuns(recent) || (groupRecent && group!.SessionMembers.Any(m => HasBigGuns(m.RecentSightings
                .Where(s => s.TimestampUtc >= group.Session!.StartUtc)))),
            ObservedKillsLast3Hours = killmails.Count(s => now - s.TimestampUtc <= TimeSpan.FromHours(3)),
            Watch = watch,
            CynoSuspect = suspect,
            Camp = MovementAnalysis.DetectCamp(list, now),
            SizeFreshness = freshness,
            LastSeenMinutes = list.Count == 0 ? 0 : Math.Max(0, (now - list[^1].TimestampUtc).TotalMinutes),
            HistoricGroupSize = previous?.PeakSize ?? 0,
            HistoricGroupHoursAgo = previous is null ? null : (now - previous.EndUtc).TotalHours
        };
    }

    /// <summary>
    /// Sightings as roam evidence. A killmail brings their whole side (same alliance, or corp) so a roam can tell
    /// whether the next mail is the same gang; zKill kills (no names) add their side's size.
    /// </summary>
    internal List<RoamEvidence> RoamEvidenceFor(IEnumerable<HostileSighting> sightings, long? characterId = null,
        IEnumerable<RecentKillActivity>? zkill = null)
    {
        var intel = new List<RoamEvidence>();
        var mails = new Dictionary<long, (DateTime At, long System, string Name, HashSet<long> Side, HashSet<long> Lost, int Size)>();
        lock (_gate)
        {
            foreach (var s in sightings)
            {
                if (s.Source == HostileSightingSource.Intel || s.KillmailId is not { } mailId)
                {
                    intel.Add(new RoamEvidence(s.TimestampUtc, s.SystemId, RoamEvidenceKind.Intel, Math.Max(1, s.ReportedCount),
                        s.CharacterId is { } id ? [id] : [], SystemName: s.SystemName));
                    continue;
                }

                if (!mails.TryGetValue(mailId, out var mail))
                    mail = (s.TimestampUtc, s.SystemId, s.SystemName, [], [], 0);
                if (s.IsVictim)
                {
                    if (s.CharacterId is { } victim) mail.Lost.Add(victim);
                }
                else
                {
                    var side = s.CharacterId is { } me && _participantsByKillmail.TryGetValue(mailId, out var parts)
                        ? SideOf(parts, me)
                        : s.CharacterId is { } self ? [self] : [];
                    foreach (var p in side) mail.Side.Add(p);
                    mail.Size = Math.Max(mail.Size, Math.Max(side.Count, s.GangSize));
                }

                mails[mailId] = mail;
            }
        }

        var evidence = intel;
        evidence.AddRange(mails.Select(kv => new RoamEvidence(kv.Value.At, kv.Value.System, RoamEvidenceKind.Killmail,
            kv.Value.Side.Count == 0 ? 0 : kv.Value.Size, kv.Value.Side, kv.Key, kv.Value.Lost, kv.Value.Name)));
        if (zkill is not null)
        {
            evidence.AddRange(zkill.Where(k => !mails.ContainsKey(k.KillmailId)).Select(k => new RoamEvidence(k.TimeUtc, k.SystemId,
                RoamEvidenceKind.Zkill, k.IsLoss ? 0 : Math.Max(1, k.Allied), characterId is { } c ? [c] : [], k.KillmailId,
                k.IsLoss && characterId is { } lost ? [lost] : null)));
        }

        return evidence;
    }

    /// <summary>The attackers on this pilot's side of a killmail (same alliance, or corp when they have none).</summary>
    private static List<long> SideOf(IReadOnlyList<KillmailParticipant> participants, long characterId)
    {
        var me = participants.FirstOrDefault(p => p.CharacterId == characterId && !p.IsVictim);
        if (me is null) return [characterId];
        static long Bloc(KillmailParticipant p) => p.AllianceId is > 0 ? p.AllianceId.Value : -(p.CorporationId ?? 0);
        var bloc = Bloc(me);
        return participants.Where(p => !p.IsVictim && Bloc(p) == bloc).Select(p => p.CharacterId).Distinct().ToList();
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
            if (!_participantsByKillmail.TryGetValue(p.KillmailId, out var list))
            {
                _participantsByKillmail[p.KillmailId] = list = [];
                _killmailExpiry.Enqueue(p.KillmailId, p.TimestampUtc);
            }

            if (list.Any(x => x.CharacterId == p.CharacterId)) continue;
            list.Add(p);
            (_killmailsByCharacter.TryGetValue(p.CharacterId, out var set) ? set : _killmailsByCharacter[p.CharacterId] = []).Add(p.KillmailId);
        }

        ExpireParticipants(now);
    }

    /// <summary>Drops killmails older than the participant window, oldest first. Caller holds _gate.</summary>
    private void ExpireParticipants(DateTime now)
    {
        var cutoff = now - ParticipantWindow;
        while (_killmailExpiry.TryPeek(out var id, out var at) && at < cutoff)
        {
            _killmailExpiry.Dequeue();
            if (!_participantsByKillmail.Remove(id, out var list)) continue;
            foreach (var p in list)
            {
                if (_killmailsByCharacter.TryGetValue(p.CharacterId, out var set) && set.Remove(id) && set.Count == 0)
                    _killmailsByCharacter.Remove(p.CharacterId);
            }
        }
    }

    /// <summary>
    /// Forgets names of pilots nothing refers to any more (not tracked, on no kept killmail, in no group). Run with
    /// the periodic prune. Caller holds _gate.
    /// </summary>
    private void TrimNames()
    {
        var keep = new HashSet<long>(_killmailsByCharacter.Keys);
        foreach (var list in _recentByName.Values)
        {
            foreach (var s in list)
            {
                if (s.CharacterId is { } id) keep.Add(id);
            }
        }

        keep.UnionWith(Volatile.Read(ref _groupKeyByCharacterId).Keys);
        keep.UnionWith(Volatile.Read(ref _rosterMemberIds));
        foreach (var id in _nameById.Keys.Where(id => !keep.Contains(id)).ToList()) _nameById.Remove(id);
    }

    /// <summary>Expires old killmails and pilots from memory and forgets names nothing refers to.</summary>
    internal void Housekeep()
    {
        lock (_gate)
        {
            ExpireParticipants(UtcNow);
            TrimMemory(UtcNow);
            TrimNames();
        }
    }

    internal int KnownNameCount { get { lock (_gate) return _nameById.Count; } }
    internal int KillmailsInMemory { get { lock (_gate) return _participantsByKillmail.Count; } }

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

    /// <param name="keepKillmailOnly">Replays: bring back pilots only ever seen on killmails too, as the live tracker had them.</param>
    internal async Task WarmFromStoreAsync(CancellationToken cancellationToken, bool keepKillmailOnly = false)
    {
        var loaded = await _store.GetSightingsSinceAsync(UtcNow - MemoryWindow, 5000, cancellationToken);
        // Older builds recorded every attacker on a killmail. Leave those rows in the store, but don't bring back pilots
        // who were only ever an anonymous name on a mail.
        var recent = loaded.GroupBy(s => s.Name, StringComparer.OrdinalIgnoreCase)
            .Where(g => keepKillmailOnly || g.Any(s => s.Source == HostileSightingSource.Intel || s.IsVictim || s.KillmailRole is not null)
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

        var participants = await _store.GetParticipantsSinceAsync(UtcNow - ParticipantWindow, WarmParticipantLimit, cancellationToken);
        lock (_gate) AddParticipants(participants, UtcNow);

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
        var removed = await _store.PruneAsync(UtcNow - retention, cancellationToken);
        if (removed > 0) _logger.LogInformation("Pruned {Count} threat intel rows older than {Days} days.", removed, retention.TotalDays);
        Housekeep();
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
                if (Interlocked.Exchange(ref _groupsDirty, 0) == 0 && UtcNow - lastRun < TimeSpan.FromMinutes(1)) continue;
                lastRun = UtcNow;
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
        var now = UtcNow;
        _nextLeaderByUnit = [];
        var active = GetActiveHostiles(GroupActiveWindow).Where(h => h.CharacterId is not null).ToList();
        var byId = active.GroupBy(h => h.CharacterId!.Value).ToDictionary(g => g.Key, g => g.First());
        var members = byId.Values.Select(h => new GroupMember(h.CharacterId!.Value, h.Name,
            h.Profile?.CorporationId ?? 0, h.Profile?.AllianceId)).ToList();
        var retention = await GetRetentionAsync(cancellationToken);
        var groupWindow = retention < GroupEvidenceWindow ? retention : GroupEvidenceWindow;
        var coSightings = await _store.GetCoSightingsAmongAsync(byId.Keys.ToList(), now - groupWindow, cancellationToken);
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
        // Losses we know of from zKill (the live feed misses kills outside the map, e.g. a shuttle lost in highsec).
        var knownLosses = active.Where(h => KnownLossUtc(h.Profile) is not null)
            .ToDictionary(h => h.CharacterId!.Value, h => KnownLossUtc(h.Profile)!.Value);
        var usedKeys = new HashSet<long>();
        var evidenceByUnit = new Dictionary<string, IReadOnlyList<HostileSighting>>();
        foreach (var group in inferred)
        {
            var groupActive = group.Members.Select(m => byId[m.CharacterId]).ToList();
            // Usual companions are only candidates: who is with whom now comes from where each was last seen. Members out
            // in two places at once are two gangs; members alone, dead or not seen lately are tracked on their own.
            var presence = GroupPresence.Evaluate(groupActive, PresenceDistance, now, knownLosses, FleetSharedReports(groupActive));
            foreach (var gang in presence.Gangs)
            {
                var gangIds = gang.Members.Select(m => m.CharacterId!.Value).ToHashSet();
                // The group's key stays with the gang holding its lowest id; another gang is keyed by its own lowest id.
                var key = gangIds.Contains(group.Key) && usedKeys.Add(group.Key) ? group.Key : gangIds.Min();
                usedKeys.Add(key);
                foreach (var id in gangIds) keyByCharacter[id] = key;

                var splitOff = new Dictionary<string, string>(presence.Away, StringComparer.OrdinalIgnoreCase);
                foreach (var other in presence.Gangs.Where(g => g != gang))
                {
                    foreach (var m in other.Members)
                        splitOff[m.Name] = $"with {other.Members.Count - 1} other{(other.Members.Count == 2 ? "" : "s")} in {other.Anchor.SystemName} {GroupPresence.Describe(now - other.Anchor.TimestampUtc)} ago";
                }

                // The gang's roam, trail, roster and sizes come only from its own evidence: its members' sightings on one
                // plausible path to where it is now, and the killmails on that path.
                var evidence = GroupPresence.Evidence(gang, PresenceDistance, now);
                var intelSeen = lastIntelById.Where(kv => gangIds.Contains(kv.Key) && kv.Value > DateTime.MinValue).ToDictionary();
                var sessions = RoamSessions.Split(RoamEvidenceFor(evidence));
                var session = RoamSessions.Current(sessions, now);
                var previous = RoamSessions.Previous(sessions, now) is { } p && now - p.EndUtc <= RosterWindow ? p : null;
                bool OnPath(KillmailParticipant mail) => evidence.Any(s => s.KillmailId == mail.KillmailId)
                    || evidence.Any(s => Math.Abs((s.TimestampUtc - mail.TimestampUtc).TotalMinutes) <= 30
                                         && (s.SystemId == mail.SystemId || PresenceDistance(s.SystemId, mail.SystemId, GroupPresence.NearJumps) is not null));
                var roster = session is null ? null
                    : BuildSessionRoster(recentParticipants, gangIds, intelSeen, session.StartUtc - TimeSpan.FromMinutes(1), DateTime.MaxValue, now, OnPath);
                // Deaths after the earlier roam's last sighting, up to the next roam, are still its losses.
                var previousEnd = previous is null ? now
                    : sessions.SkipWhile(s => s != previous).Skip(1).FirstOrDefault() is { } next ? next.StartUtc - TimeSpan.FromMinutes(1) : now;
                var previousRoster = previous is null ? null
                    : BuildSessionRoster(recentParticipants, gangIds, intelSeen, previous.StartUtc - TimeSpan.FromMinutes(1),
                        previousEnd, previousEnd, OnPath);
                foreach (var r in new[] { roster, previousRoster })
                {
                    if (r is null) continue;
                    foreach (var m in r.Members.Where(m => m.Status != RosterStatus.Gone)) rosterIds.Add(m.CharacterId);
                }

                var view = BuildGroupView(group with { Key = key }, gang.Members, now, roster, session: session,
                    previous: ToPreviousRoam(previous, previousRoster), splitOff: splitOff, evidence: evidence, participants: recentParticipants);
                evidenceByUnit[view.UnitKey] = evidence;
                views.Add(view);
            }
        }

        // Every pilot outside a group is a unit of its own, so the units list tracks each hostile exactly once.
        var units = new List<HostileGroupView>(views);
        foreach (var solo in GetActiveHostiles(GroupActiveWindow).Where(h => h.CharacterId is not { } sid || !keyByCharacter.ContainsKey(sid)))
        {
            var member = new GroupMember(solo.CharacterId ?? 0, solo.Name, solo.Profile?.CorporationId ?? 0, solo.Profile?.AllianceId);
            var soloSessions = RoamSessions.Split(RoamEvidenceFor(solo.RecentSightings, solo.CharacterId, solo.Profile?.RecentKills));
            var soloPrevious = RoamSessions.Previous(soloSessions, now) is { } sp && now - sp.EndUtc <= RosterWindow ? sp : null;
            units.Add(BuildGroupView(new InferredGroup { Key = solo.CharacterId ?? 0, Members = [member] }, [solo], now, null, solo: true,
                session: RoamSessions.Current(soloSessions, now), previous: ToPreviousRoam(soloPrevious, null)));
        }

        // Crews and pilots fighting together are one fleet: link them, and give each fleet of several one view that
        // replaces its units' (kept on it as MergedUnits).
        var link = LinkFleets(units, evidenceByUnit, recentParticipants, byId, now);
        var unitByKey = units.GroupBy(u => u.UnitKey).ToDictionary(g => g.Key, g => g.First());
        var fleetViews = new List<HostileGroupView>();
        var fleetMates = new Dictionary<long, HashSet<long>>();
        var mergedAway = new HashSet<string>();
        _nextMainSystemByFleet = [];
        foreach (var fleet in link.Fleets)
        {
            var children = fleet.UnitKeys.Where(unitByKey.ContainsKey).Select(k => unitByKey[k]).ToList();
            if (children.Count == 0) continue;
            if (children.Count == 1)
            {
                var only = children[0];
                only.FleetKey = fleet.Key;
                only.PossibleLinks = fleet.PossibleLinks;
                only.AlliedHints = fleet.AlliedHints;
                continue;
            }

            // The fleet shows as its main body; parts away from it (scouts, stragglers, a squad holding a system nearby)
            // show as entries of their own under it, and parts too far off to be with it on their own.
            var detach = DetachFleet(fleet, children, evidenceByUnit, now);
            var mainKeys = detach.Main.ToHashSet(StringComparer.Ordinal);
            var mainChildren = children.Where(c => mainKeys.Contains(c.UnitKey)).ToList();
            if (mainChildren.Count == 0) mainChildren = children.ToList();
            var fleetView = BuildFleetView(fleet, mainChildren, evidenceByUnit, recentParticipants, lastIntelById, now);
            fleetViews.Add(fleetView);
            foreach (var child in children) mergedAway.Add(child.UnitKey);
            foreach (var squad in detach.Detached)
            {
                var squadChildren = children.Where(c => squad.UnitKeys.Contains(c.UnitKey)).ToList();
                var squadView = squadChildren.Count == 1 ? squadChildren[0]
                    : BuildFleetView(fleet with { Key = $"{fleet.Key}/d:{squad.UnitKeys[0]}", UnitKeys = squad.UnitKeys },
                        squadChildren, evidenceByUnit, recentParticipants, lastIntelById, now);
                squadView.FleetKey = fleet.Key;
                squadView.ParentKey = fleetView.UnitKey;
                squadView.Detachment = squad.Detachment;
                fleetViews.Add(squadView);
            }

            foreach (var key in detach.Released)
            {
                var released = unitByKey[key];
                released.ReleasedFrom = fleetView.UnitKey;
                fleetViews.Add(released);
            }

            // Fleet-wide facts (friendly fire, rosters) still count every linked part, wherever it is.
            var mates = children.SelectMany(c => c.ActiveMembers).Select(m => m.CharacterId).OfType<long>()
                .Concat(fleetView.Roster?.Members.Where(m => m.Status != RosterStatus.Gone).Select(m => m.CharacterId) ?? [])
                .ToHashSet();
            foreach (var id in children.SelectMany(c => c.ActiveMembers).Select(m => m.CharacterId).OfType<long>()) keyByCharacter[id] = fleetView.Key;
            foreach (var id in mates) fleetMates[id] = mates;
            if (fleetView.Roster is { } fleetRoster)
                foreach (var m in fleetRoster.Members.Where(m => m.Status != RosterStatus.Gone)) rosterIds.Add(m.CharacterId);
        }

        units = units.Where(u => !mergedAway.Contains(u.UnitKey)).Concat(fleetViews).ToList();
        views = units.Where(u => !u.IsSolo).ToList();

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
            _fleetMatesByCharacter = fleetMates;
        }

        _leaderByUnit = _nextLeaderByUnit;
        _mainSystemByFleet = _nextMainSystemByFleet;

        Volatile.Write(ref _groups, views.OrderByDescending(v => v.MaxScore).ThenByDescending(v => v.LastSighting.TimestampUtc).ToList());
        Volatile.Write(ref _units, units.OrderByDescending(v => v.MaxScore).ThenByDescending(v => v.LastSighting.TimestampUtc).ToList());
        RaiseChanged();
    }

    /// <summary>
    /// Reports that carried one of these pilots and another pilot of their fleet (last run's): every attacker on a killmail
    /// counts, not only those recorded as sightings, and intel lines naming both.
    /// </summary>
    private HashSet<string> FleetSharedReports(IReadOnlyList<TrackedHostile> members)
    {
        var shared = new HashSet<string>();
        lock (_gate)
        {
            foreach (var member in members)
            {
                if (member.CharacterId is not { } id || !_fleetMatesByCharacter.TryGetValue(id, out var mates)) continue;
                if (_killmailsByCharacter.TryGetValue(id, out var mails))
                {
                    foreach (var mail in mails)
                    {
                        if (_participantsByKillmail.TryGetValue(mail, out var parts)
                            && parts.Any(p => !p.IsVictim && p.CharacterId != id && mates.Contains(p.CharacterId))
                            && parts.Any(p => !p.IsVictim && p.CharacterId == id))
                            shared.Add($"km:{mail}");
                    }
                }

                foreach (var s in member.RecentSightings.Where(s => s.Source == HostileSightingSource.Intel))
                {
                    if (_idsByReportKey.TryGetValue(s.ReportKey, out var ids) && ids.Any(o => o != id && mates.Contains(o))) shared.Add(s.ReportKey);
                }
            }
        }

        return shared;
    }

    /// <summary>Runs <see cref="FleetLinker"/> over the units just built, carrying its state from the last run.</summary>
    private FleetLinkResult LinkFleets(IReadOnlyList<HostileGroupView> units, IReadOnlyDictionary<string, IReadOnlyList<HostileSighting>> evidenceByUnit,
        List<KillmailParticipant> participants, IReadOnlyDictionary<long, TrackedHostile> byId, DateTime now)
    {
        var options = FleetOptions;
        var since = now - options.ActiveWindow;
        // Affiliation: the profile's, else the pilot's latest killmail's (pilots seen only on mails have no profile yet).
        var mailAffiliation = participants.OrderBy(p => p.TimestampUtc)
            .GroupBy(p => p.CharacterId).ToDictionary(g => g.Key, g => g.Last());
        (long? Corp, long? Alliance) Affiliation(long id)
        {
            if (byId.TryGetValue(id, out var h) && h.Profile is { CorporationId: > 0 } p) return (p.CorporationId, p.AllianceId);
            return mailAffiliation.TryGetValue(id, out var mp) ? (mp.CorporationId, mp.AllianceId) : (null, null);
        }

        static long? Mode(IEnumerable<long?> values) => values.Where(v => v is > 0)
            .GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();

        var fleetUnits = new List<FleetUnit>(units.Count);
        foreach (var unit in units)
        {
            var sightings = evidenceByUnit.TryGetValue(unit.UnitKey, out var ev) ? ev : unit.ActiveMembers.SelectMany(m => m.RecentSightings).ToList();
            var members = unit.ActiveMembers.Select(m => m.CharacterId).OfType<long>().ToHashSet();
            var affiliations = members.Select(Affiliation).ToList();
            var first = sightings.Count > 0 ? sightings.Min(s => s.TimestampUtc) : unit.LastSighting.TimestampUtc;
            fleetUnits.Add(new FleetUnit(unit.UnitKey, unit.Name, members, first,
                Mode(affiliations.Select(a => a.Corp)), Mode(affiliations.Select(a => a.Alliance)),
                CollapseTrail(sightings).Select(s => new FleetStop(s.TimestampUtc, s.SystemId, s.ReportKey, s.Source == HostileSightingSource.Killmail)).ToList(),
                unit.IsSolo));
        }

        var killmails = participants.Where(p => p.TimestampUtc >= since && p.TimestampUtc <= now.AddMinutes(1))
            .GroupBy(p => p.KillmailId)
            .Select(g => new FleetKillmail(g.Key, g.Min(p => p.TimestampUtc), g.First().SystemId,
                g.Where(p => !p.IsVictim).Select(p => new FleetKillmailPilot(p.CharacterId, p.CorporationId, p.AllianceId, p.ShipTypeId)).ToList(),
                g.Where(p => p.IsVictim).Select(p => new FleetKillmailPilot(p.CharacterId, p.CorporationId, p.AllianceId, p.ShipTypeId)).FirstOrDefault()))
            .ToList();

        FleetLinkState previous;
        lock (_fleetGate) previous = _fleetState;
        var result = FleetLinker.Link(fleetUnits, killmails, previous, PresenceDistance, now, options,
            _ships is null ? null : t => _ships.GroupOf(t));
        lock (_fleetGate) _fleetState = result.State;

        LastFleetPairs = result.Pairs;
        return result;
    }

    /// <summary>
    /// One view for a fleet of several units: the union of their members, evidence and killmails, with the roster, roam,
    /// trail, doctrine and leader built once over that union (so nothing is counted twice), named after its oldest crew.
    /// </summary>
    /// <summary>Where the fleet's main body is and which of its parts are away from it (see <see cref="FleetDetachment"/>).</summary>
    private DetachResult DetachFleet(LinkedFleet fleet, IReadOnlyList<HostileGroupView> children,
        IReadOnlyDictionary<string, IReadOnlyList<HostileSighting>> evidenceByUnit, DateTime now)
    {
        var names = children.SelectMany(c => c.ActiveMembers).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var crewKeys = children.Where(c => !c.IsSolo).Select(c => c.Key).ToHashSet();
        var parts = children.Select(c => new DetachPart(c.UnitKey, c.ActiveMembers, c.LastSighting,
            evidenceByUnit.TryGetValue(c.UnitKey, out var ev) ? ev : c.ActiveMembers.SelectMany(m => m.RecentSightings).ToList(),
            FlewWithFleet: !c.IsSolo)).ToList();
        bool IsFleetCyno(TrackedHostile m) => m.CynoSuspect is { } s
            && ((s.LinkedGroupKey is { } gk && crewKeys.Contains(gk)) || names.Contains(s.LinkedTo));
        var result = FleetDetachment.Split(parts, _mainSystemByFleet.TryGetValue(fleet.Key, out var previous) ? previous : null,
            PresenceDistance, _ships is null ? null : t => _ships.GroupOf(t), IsFleetCyno, now);
        _nextMainSystemByFleet[fleet.Key] = result.MainSystemId;
        return result;
    }

    private HostileGroupView BuildFleetView(LinkedFleet fleet, IReadOnlyList<HostileGroupView> children,
        IReadOnlyDictionary<string, IReadOnlyList<HostileSighting>> evidenceByUnit, List<KillmailParticipant> participants,
        IReadOnlyDictionary<long, DateTime> lastIntelById, DateTime now)
    {
        var keyUnit = children.FirstOrDefault(c => c.UnitKey == FleetLinker.UnitOfFleetKey(fleet.Key)) ?? children[0];
        var active = children.SelectMany(c => c.ActiveMembers).DistinctBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
        var ids = active.Select(m => m.CharacterId).OfType<long>().ToHashSet();
        var names = active.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var group = new InferredGroup
        {
            Key = keyUnit.Key,
            Members = children.SelectMany(c => c.AllMembers).DistinctBy(m => m.CharacterId).ToList(),
            Cohesion = children.Max(c => c.Cohesion)
        };
        var evidence = children
            .SelectMany(c => evidenceByUnit.TryGetValue(c.UnitKey, out var ev) ? ev : c.ActiveMembers.SelectMany(m => m.RecentSightings))
            .Distinct().OrderBy(s => s.TimestampUtc).ToList();
        var intelSeen = lastIntelById.Where(kv => ids.Contains(kv.Key) && kv.Value > DateTime.MinValue).ToDictionary();
        // Crews joining make the fleet jump in size: at a merge time that is the merge, not a new gang.
        var sessions = RoamSessions.Split(RoamEvidenceFor(evidence), fleet.JoinedUtc.Values.Distinct());
        var session = RoamSessions.Current(sessions, now);
        var previous = RoamSessions.Previous(sessions, now) is { } p && now - p.EndUtc <= RosterWindow ? p : null;
        bool OnPath(KillmailParticipant mail) => evidence.Any(s => s.KillmailId == mail.KillmailId)
            || evidence.Any(s => Math.Abs((s.TimestampUtc - mail.TimestampUtc).TotalMinutes) <= 30
                                 && (s.SystemId == mail.SystemId || PresenceDistance(s.SystemId, mail.SystemId, GroupPresence.NearJumps) is not null));
        var roster = session is null ? null
            : BuildSessionRoster(participants, ids, intelSeen, session.StartUtc - TimeSpan.FromMinutes(1), DateTime.MaxValue, now, OnPath);
        var previousEnd = previous is null ? now
            : sessions.SkipWhile(s => s != previous).Skip(1).FirstOrDefault() is { } next ? next.StartUtc - TimeSpan.FromMinutes(1) : now;
        var previousRoster = previous is null ? null
            : BuildSessionRoster(participants, ids, intelSeen, previous.StartUtc - TimeSpan.FromMinutes(1), previousEnd, previousEnd, OnPath);
        var splitOff = children.SelectMany(c => c.SplitOff).Where(kv => !names.Contains(kv.Key))
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
        // Named after its likely FC across the whole fleet (roster pilots too); the key stays the fleet's.
        var view = BuildGroupView(group, active, now, roster, session: session, previous: ToPreviousRoam(previous, previousRoster),
            splitOff: splitOff, evidence: evidence, fleetKey: fleet.Key, participants: participants);
        view.FleetKey = fleet.Key;
        view.MergedFrom = fleet.UnitKeys;
        view.MergedUnits = children;
        view.MergeTimesUtc = fleet.JoinedUtc;
        view.MergeConfidence = fleet.Confidence;
        view.MergeReasons = fleet.Reasons;
        view.PossibleLinks = fleet.PossibleLinks;
        view.AlliedHints = fleet.AlliedHints;
        return view;
    }

    /// <summary>
    /// The pilot's newest loss we know of from zKill: the deep pass's newest loss, a loss found by the recent-activity check,
    /// or (profiles from before losses were kept) a newest killmail that is none of their kills.
    /// </summary>
    internal static DateTime? KnownLossUtc(PilotThreatProfile? profile)
    {
        if (profile is null) return null;
        var loss = profile.LastLossUtc;
        foreach (var k in profile.RecentKills.Where(k => k.IsLoss))
            if (loss is null || k.TimeUtc > loss) loss = k.TimeUtc;
        if (profile.LastLossUtc is null && profile.DeepAnalysisComplete && profile.LastKillmailUtc is { } newest
            && profile.RecentKillTimesUtc.All(t => Math.Abs((t - newest).TotalSeconds) > 1)
            && (loss is null || newest > loss))
        {
            loss = newest;
        }

        return loss;
    }

    /// <summary>The fleet's roster from its killmails in one roam's time range (two passes, so an untracked member dying counts).</summary>
    private RosterView? BuildSessionRoster(List<KillmailParticipant> participants, HashSet<long> memberIds,
        Dictionary<long, DateTime> intelSeen, DateTime fromUtc, DateTime toUtc, DateTime asOfUtc,
        Func<KillmailParticipant, bool>? onPath = null)
    {
        // Only mails where the gang could have been: a member's kill elsewhere at the same time was another gang's.
        var mailsOnPath = participants.Where(p => p.TimestampUtc >= fromUtc && p.TimestampUtc <= toUtc)
            .GroupBy(p => p.KillmailId).Where(g => onPath is null || onPath(g.First())).Select(g => g.Key).ToHashSet();
        var inRange = participants.Where(p => mailsOnPath.Contains(p.KillmailId)).ToList();
        var groupMails = inRange.Where(p => memberIds.Contains(p.CharacterId)).Select(p => p.KillmailId).ToHashSet();
        var seen = intelSeen.Where(kv => kv.Value >= fromUtc && kv.Value <= toUtc).ToDictionary();
        var roster = FleetRoster.Build(inRange.Where(p => groupMails.Contains(p.KillmailId)).ToList(), memberIds, seen, asOfUtc);
        if (roster is not null)
        {
            var onRoster = roster.Members.Select(m => m.CharacterId).ToHashSet();
            var rosterMails = inRange.Where(p => onRoster.Contains(p.CharacterId)).Select(p => p.KillmailId).ToHashSet();
            if (rosterMails.Count > groupMails.Count)
                roster = FleetRoster.Build(inRange.Where(p => rosterMails.Contains(p.KillmailId)).ToList(), memberIds, seen, asOfUtc);
        }

        return roster is null ? null : WithRosterNames(roster);
    }

    private static PreviousRoam? ToPreviousRoam(RoamSession? session, RosterView? roster) => session is null ? null : new PreviousRoam
    {
        StartUtc = session.StartUtc,
        EndUtc = session.EndUtc,
        SystemName = session.LastSystemName,
        PeakSize = Math.Max(session.PeakSize, roster?.LastMailTotal ?? 0),
        Kills = Math.Max(session.Kills, roster?.KillmailCount ?? 0),
        Lost = roster?.Lost ?? session.Lost.Count,
        LostMembers = roster?.Members.Where(m => m.Status == RosterStatus.Lost).ToList() ?? []
    };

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
                KillmailCount = roster.KillmailCount,
                KillmailIds = roster.KillmailIds,
                LossKillmailIds = roster.LossKillmailIds
            };
        }
    }

    /// <summary>Jumps between two systems for <see cref="GroupPresence"/>; 0 (near) while the map isn't loaded, so nobody is split on no data.</summary>
    private int? PresenceDistance(long from, long to, int maxDepth)
    {
        var graph = _jumpGraph;
        if (!graph.Contains(from) || !graph.Contains(to)) return 0;
        return graph.Distance(from, to, maxDepth);
    }

    internal HostileGroupView BuildGroupView(InferredGroup group, IReadOnlyList<TrackedHostile> active, DateTime now,
        RosterView? roster = null, bool solo = false, RoamSession? session = null, PreviousRoam? previous = null,
        IReadOnlyDictionary<string, string>? splitOff = null, IReadOnlyList<HostileSighting>? evidence = null,
        string? fleetKey = null, IReadOnlyList<KillmailParticipant>? participants = null)
    {
        // A gang's view is built from its own evidence only (see GroupPresence.Evidence); a lone pilot's from all of theirs.
        var sightings = evidence ?? active.SelectMany(h => h.RecentSightings).ToList();
        var sessionStart = session?.StartUtc ?? DateTime.MaxValue;
        var sessionMembers = active.Where(h => sightings.Any(s => s.TimestampUtc >= sessionStart
            && string.Equals(s.Name, h.Name, StringComparison.OrdinalIgnoreCase))).ToList();
        var trail = CollapseTrail(sightings);
        var last = trail.Count > 0 ? trail[^1] : active.Select(h => h.LastSighting).MaxBy(s => s.TimestampUtc)!;
        var camp = MovementAnalysis.DetectCamp(trail, now);
        var reportedRecently = sightings
            .Where(s => now - s.TimestampUtc <= GroupSizeWindow && !s.IsVictim)
            .Select(s => s.GangSize)
            .DefaultIfEmpty(0)
            .Max();
        // Only fresh reports where the group is now count towards its current size. With a killmail roster, the roster
        // (which subtracts losses) stands in for the raw killmail headcounts.
        var reportedHere = sightings
            .Where(s => !s.IsVictim && s.SystemId == last.SystemId && now - s.TimestampUtc <= TimeSpan.FromMinutes(30)
                        && s.TimestampUtc >= sessionStart
                        && (roster is null || s.Source == HostileSightingSource.Intel))
            .Select(s => s.GangSize)
            .DefaultIfEmpty(0)
            .Max();
        // The largest single fresh report this roam, anywhere on its path (a killmail's side, or an intel count).
        var largestFresh = sightings
            .Where(s => !s.IsVictim && now - s.TimestampUtc <= TimeSpan.FromMinutes(30) && s.TimestampUtc >= sessionStart)
            .Select(s => s.GangSize)
            .DefaultIfEmpty(0)
            .Max();
        // A merged fleet's parts were often seen apart: its largest fresh report counts wherever it was made.
        if (fleetKey is not null) reportedHere = Math.Max(reportedHere, largestFresh);
        var estimated = Math.Max(active.Count, reportedRecently);
        // Who is actually together right now. A gang's members are (GroupPresence put them there), each counting fully when
        // seen within 30m of the gang's newest sighting and fading out towards 2h before it. For anything else, members
        // seen this roam near the group's last system.
        var togetherNow = evidence is not null ? GangHeadcount(active, now) : active.Count(h => h.LastSighting.TimestampUtc >= sessionStart && !h.LastSighting.IsVictim
            && (h.LastSighting.SystemId == last.SystemId
                || _jumpGraph.Distance(h.LastSighting.SystemId, last.SystemId, ActiveSizeJumps) is not null));
        var rosterStrength = session is not null && roster is { LastMailUtc: not null } ? roster.StrengthNow : 0;
        var together = session is null ? 0 : RoamSessions.Confidence(now - session.EndUtc);
        var activeSize = Math.Max(1, Math.Max(Math.Max(togetherNow, reportedHere), rosterStrength));
        var confirmed = Math.Clamp(Math.Max(togetherNow, rosterStrength), 1, activeSize);
        var sizeRange = new SizeRange(confirmed, Math.Max(activeSize, largestFresh));
        var capitalsNow = active.Count(h => h.InCapital);

        static long? Mode(IEnumerable<long?> values) => values.Where(v => v is > 0)
            .GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
        // Each pilot once, in their latest ship: from sightings, and from the roster (pilots seen only on killmails).
        var latestShip = new Dictionary<string, (DateTime At, int Ship)>(StringComparer.OrdinalIgnoreCase);
        void Ship(string who, DateTime at, int ship)
        {
            if (CapsuleTypeIds.Contains(ship)) return;
            if (!latestShip.TryGetValue(who, out var seen) || at > seen.At) latestShip[who] = (at, ship);
        }

        foreach (var s in sightings.Where(s => s.ShipTypeId is > 0)) Ship(s.CharacterId?.ToString() ?? s.Name, s.TimestampUtc, s.ShipTypeId!.Value);
        if (roster is not null)
            foreach (var m in roster.Members.Where(m => m.Status != RosterStatus.Gone && m.LastShipTypeId is > 0))
                Ship(m.CharacterId.ToString(), m.LastSeenUtc, m.LastShipTypeId!.Value);
        var doctrine = latestShip.Values.Select(v => v.Ship)
            .Concat(active.Where(h => h.RecentSightings.All(s => s.ShipTypeId is null) && h.Profile?.TopShips.Count > 0
                                      && !(h.CharacterId is { } cid && latestShip.ContainsKey(cid.ToString())))
                .Select(h => (int)h.Profile!.TopShips[0].Id))
            .GroupBy(id => id)
            .Select(g => (ShipTypeId: g.Key, Count: g.Count()))
            .OrderByDescending(x => x.Count)
            .Take(5)
            .ToList();
        var scored = active.Where(h => h.Profile is not null).ToList();
        // The group is named after its likely FC/leader, or its highest-scored member when we can't tell.
        var leader = solo ? null : ChooseLeader(fleetKey ?? $"g:{group.Key}", active, roster, participants,
            session?.StartUtc ?? now - TimeSpan.FromHours(2));
        var top = leader?.Pilot ?? scored.MaxBy(h => h.Profile!.Score) ?? active[0];
        var (archetypes, memberTagNotes) = GroupArchetypes(scored, active.Count, solo);

        var groupScore = 0;
        if (scored.Count > 0)
        {
            var strongest = scored.MaxBy(h => h.Profile!.CapabilityScore)!;
            var capability = new ThreatScoreResult(strongest.Profile!.CapabilityScore, scored.Max(h => h.Profile!.Confidence),
                ThreatScoreCalculator.LevelFor(strongest.Profile.CapabilityScore), [$"strongest member {strongest.Name}"]);
            var recentSightings = sightings.Where(s => s.TimestampUtc >= sessionStart).ToList();
            var killmailCounts = recentSightings.Where(s => s.Source == HostileSightingSource.Killmail && !s.IsVictim).ToList();
            var reporters = recentSightings.Where(s => s.Source == HostileSightingSource.Intel)
                .Select(s => s.Reporter ?? s.ReportKey).Distinct(StringComparer.OrdinalIgnoreCase).Count();
            var corroboratedSize = Math.Max(Math.Max(togetherNow, rosterStrength), roster is not null ? 0
                : killmailCounts.Where(s => s.SystemId == last.SystemId).Select(s => s.GangSize).DefaultIfEmpty(0).Max());
            var situation = new ThreatSituation
            {
                ObservedGroupSize = activeSize,
                GroupCorroborated = corroboratedSize >= Math.Max(2, activeSize * 0.6),
                SizeFreshness = together,
                LastSeenMinutes = Math.Max(0, (now - last.TimestampUtc).TotalMinutes),
                HistoricGroupSize = previous?.PeakSize ?? 0,
                HistoricGroupHoursAgo = previous is null ? null : (now - previous.EndUtc).TotalHours,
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
            UnitKey = fleetKey ?? (solo ? $"p:{active[0].Name}" : $"g:{group.Key}"),
            IsSolo = solo,
            CapitalsNow = capitalsNow,
            Roster = roster,
            Name = solo ? active[0].Name : activeSize > 1 ? $"{top.Name} +{activeSize - 1}" : top.Name,
            Leader = leader,
            SplitOff = splitOff ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            ActiveMembers = active.OrderByDescending(h => h.Profile?.Score ?? -1).ToList(),
            AllMembers = group.Members,
            EstimatedSize = estimated,
            ActiveSize = activeSize,
            TogetherNow = togetherNow,
            DominantCorporationId = Mode(group.Members.Select(m => (long?)m.CorporationId)),
            DominantAllianceId = Mode(group.Members.Select(m => m.AllianceId)),
            Doctrine = doctrine,
            HullClasses = doctrine
                .Select(d => (Class: EveShipGroups.ClassName(_ships?.GroupOf(d.ShipTypeId)), d.Count))
                .Where(d => d.Class is not null)
                .GroupBy(d => d.Class!).Select(g => (g.Key, g.Sum(d => d.Count))).OrderByDescending(g => g.Item2).ToList(),
            MaxScore = groupScore,
            Level = scored.Count == 0 ? ThreatLevel.Unknown : ThreatScoreCalculator.LevelFor(groupScore),
            Archetypes = archetypes,
            MemberTagNotes = memberTagNotes,
            Session = session,
            PreviousRoam = previous,
            TogetherConfidence = together,
            SessionMembers = sessionMembers,
            Cohesion = group.Cohesion,
            LastSighting = last,
            Movement = MovementAnalysis.Summarize(trail, _jumpGraph),
            Trail = trail,
            Camp = camp,
            SizeRange = sizeRange
        };
    }

    private static readonly HashSet<int> CapsuleTypeIds = [670, 33328];

    /// <summary>
    /// The unit's likely FC, chosen every pass from its members and (for a fleet with a roster) every pilot on its mails this
    /// roam, profiled or not. Last pass's pick stays unless the new one is clearly better or in a Monitor.
    /// </summary>
    private GroupLeaderPick? ChooseLeader(string unitKey, IReadOnlyList<TrackedHostile> active, RosterView? roster,
        IReadOnlyList<KillmailParticipant>? participants, DateTime sinceUtc)
    {
        Func<long, int?>? groupOf = _ships is null ? null : t => _ships.GroupOf(t);
        var mailsByPilot = (participants ?? []).Where(p => !p.IsVictim && p.TimestampUtc >= sinceUtc)
            .GroupBy(p => p.CharacterId).ToDictionary(g => g.Key, g => g.ToList());
        var rosterIds = roster?.Members.Where(m => m.Status != RosterStatus.Gone).Select(m => m.CharacterId).ToHashSet() ?? [];
        int Mails(long? id) => id is { } i && rosterIds.Contains(i) && mailsByPilot.TryGetValue(i, out var ms) ? ms.Select(m => m.KillmailId).Distinct().Count() : 0;
        IEnumerable<int>? Hulls(long? id) => id is { } i && rosterIds.Contains(i) && mailsByPilot.TryGetValue(i, out var ms) ? ms.Select(m => m.ShipTypeId).OfType<int>() : null;

        var candidates = active.Select(h => GroupLeader.FromSightings(h, sinceUtc, Hulls(h.CharacterId), Mails(h.CharacterId))).ToList();
        var tracked = active.Select(h => h.CharacterId).OfType<long>().ToHashSet();
        foreach (var id in rosterIds.Where(id => !tracked.Contains(id) && mailsByPilot.ContainsKey(id)))
        {
            var mails = mailsByPilot[id];
            var last = mails.MaxBy(p => p.TimestampUtc)!;
            var name = roster!.Members.First(m => m.CharacterId == id).Name ?? last.Name ?? (TryGetName(id, out var n) ? n : $"#{id}");
            var sighting = new HostileSighting
            {
                CharacterId = id, Name = name, SystemId = last.SystemId, SystemName = string.Empty, TimestampUtc = last.TimestampUtc,
                Source = HostileSightingSource.Killmail, ReportKey = $"km:{last.KillmailId}", ShipTypeId = last.ShipTypeId,
                KillmailId = last.KillmailId, ReportedCount = 1
            };
            var pilot = new TrackedHostile { Name = name, CharacterId = id, Profile = _profiles.GetCached(id), LastSighting = sighting, RecentSightings = [sighting] };
            candidates.Add(new FcCandidate(pilot, mails.Select(p => p.ShipTypeId).OfType<int>().ToHashSet(), mails.Select(p => p.KillmailId).Distinct().Count()));
        }

        var pick = GroupLeader.Choose(candidates, groupOf, _leaderByUnit.TryGetValue(unitKey, out var previous) ? previous : null);
        if (pick?.Pilot.CharacterId is { } chosen) _nextLeaderByUnit[unitKey] = chosen;
        return pick;
    }

    /// <summary>A gang's members weighted by how fresh each one's latest sighting is next to the gang's newest one.</summary>
    internal static int GangHeadcount(IReadOnlyList<TrackedHostile> members, DateTime now)
    {
        var latest = members.Select(m => m.RecentSightings.Where(s => !s.IsVictim && s.TimestampUtc <= now.AddMinutes(1))
                .Select(s => (DateTime?)s.TimestampUtc).Max())
            .Where(t => t is not null).Select(t => t!.Value).ToList();
        if (latest.Count == 0) return members.Count;
        var newest = latest.Max();
        return Math.Max(Math.Min(2, members.Count), (int)Math.Round(latest.Sum(t => RoamSessions.Confidence(newest - t))));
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
