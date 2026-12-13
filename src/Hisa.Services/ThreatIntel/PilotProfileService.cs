using System.Collections.Concurrent;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Hisa.Services.ThreatIntel;

/// <summary>
/// Builds pilot threat profiles in two passes: zKill stats + ESI character (fast), then a deep pass over recent
/// ESI killmails (cyno fits, black ops / capital drops, companions). Profiles are cached in memory and SQLite.
/// </summary>
public sealed class PilotProfileService : BackgroundService, IPilotProfileService
{
    public const string EnabledSettingsKey = "ThreatIntel.Enabled";
    public const string DeepAnalysisSettingsKey = "ThreatIntel.DeepAnalysis";
    internal static readonly TimeSpan StatsLifetime = TimeSpan.FromHours(6);
    internal static readonly TimeSpan DeepLifetime = TimeSpan.FromHours(24);
    private const int DeepKillCount = 40;
    private const int DeepLossCount = 20;
    /// <summary>Killboard companions are only recorded from this recent: groups are about who flies together now.</summary>
    internal static readonly TimeSpan CompanionWindow = TimeSpan.FromDays(Hisa.Data.Database.ThreatIntelStore.DefaultRetentionDays);
    /// <summary>At most this many companions per profiled pilot (their most frequent), as for live killmails.</summary>
    internal const int MaxCompanionsPerPilot = 100;
    /// <summary>Profiles not refreshed for this long leave memory (SQLite still has them until retention drops them).</summary>
    internal static readonly TimeSpan MemoryLifetime = TimeSpan.FromDays(2);
    private static readonly TimeSpan TrimInterval = TimeSpan.FromHours(1);
    internal static readonly TimeSpan RecentActivityThrottle = TimeSpan.FromMinutes(15);
    internal static readonly TimeSpan RecentActivityWindow = TimeSpan.FromHours(3);
    private const int RecentActivityKills = 3;
    /// <summary>Their newest losses too: a death since the last sighting ends whoever they were flying with.</summary>
    private const int RecentActivityLosses = 2;

    private readonly IHostileSightingStore _store;
    private readonly ZkillboardApiClient _zkill;
    private readonly ThreatIntelEsiClient _esi;
    private readonly ShipTypeCatalog _ships;
    private readonly ISettingsService _settings;
    private readonly ILogger<PilotProfileService> _logger;
    private readonly ConcurrentDictionary<long, PilotThreatProfile> _profiles = new();
    private readonly PriorityQueue<(long Id, string Name), int> _queue = new();
    private readonly Dictionary<long, int> _queuedPriority = [];
    private readonly object _queueGate = new();
    private readonly SemaphoreSlim _queueSignal = new(0, int.MaxValue);
    // Light "who are they flying with now" checks: run only when no profile work is waiting.
    private readonly Queue<(long Id, string Name)> _recentQueue = new();
    private readonly HashSet<long> _recentQueued = [];
    private readonly Dictionary<long, DateTime> _recentRequestedUtc = [];
    private long _sequence;
    private DateTime _nextTrimUtc = DateTime.MinValue;

    public PilotProfileService(
        IHostileSightingStore store,
        ZkillboardApiClient zkill,
        ThreatIntelEsiClient esi,
        ShipTypeCatalog ships,
        ISettingsService settings,
        ILogger<PilotProfileService> logger)
    {
        _store = store;
        _zkill = zkill;
        _esi = esi;
        _ships = ships;
        _settings = settings;
        _logger = logger;
    }

    public event EventHandler<PilotThreatProfile>? ProfileUpdated;

    public PilotThreatProfile? GetCached(long characterId) => _profiles.TryGetValue(characterId, out var p) ? p : null;

    public void RequestProfile(long characterId, string name, int priority = 0)
    {
        if (characterId <= 0) return;
        if (_profiles.TryGetValue(characterId, out var cached) && IsFresh(cached, deepWanted: false, DateTime.UtcNow)
            && cached.DeepAnalysisComplete && DateTime.UtcNow - cached.DeepFetchedUtc < DeepLifetime)
        {
            return;
        }

        lock (_queueGate)
        {
            if (_queuedPriority.TryGetValue(characterId, out var existing) && existing >= priority) return;
            _queuedPriority[characterId] = priority;
            // Higher priority first; among equals, the most recent request first.
            _queue.Enqueue((characterId, name), -priority * 1_000_000 - (int)(Interlocked.Increment(ref _sequence) % 1_000_000));
        }

        _queueSignal.Release();
    }

    public void RequestRecentActivity(long characterId, string name)
    {
        if (characterId <= 0) return;
        var now = DateTime.UtcNow;
        lock (_queueGate)
        {
            if (_recentQueued.Contains(characterId)) return;
            if (_recentRequestedUtc.TryGetValue(characterId, out var last) && now - last < RecentActivityThrottle) return;
            _recentRequestedUtc[characterId] = now;
            _recentQueued.Add(characterId);
            _recentQueue.Enqueue((characterId, name));
        }

        _queueSignal.Release();
    }

    public ThreatScoreResult Rescore(PilotThreatProfile profile, ThreatSituation situation, DateTime nowUtc)
    {
        var capability = ThreatScoreCalculator.Compute(new ThreatScoreInput(
            profile.Stats,
            new ThreatClassification
            {
                Archetypes = profile.Archetypes, EvidenceWindowDays = profile.EvidenceWindowDays, Strength = profile.ArchetypeStrength
            },
            profile.DeepAnalysisComplete,
            profile.DeepKillmailCount,
            profile.RecentKillTimesUtc,
            nowUtc));
        return ThreatScoreCalculator.ApplySituation(capability, profile.Archetypes, profile.RecentKillTimesUtc, situation, nowUtc);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await _store.InitializeAsync(stoppingToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "Failed to initialize threat intel store.");
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            if (!await _queueSignal.WaitAsync(TrimInterval, stoppingToken))
            {
                TrimMemory(DateTime.UtcNow);
                continue;
            }

            TrimMemory(DateTime.UtcNow);
            (long Id, string Name) next;
            var recentCheck = false;
            lock (_queueGate)
            {
                // Recent-activity checks first: a few cached killmails each, and they say who someone is with right now.
                // Behind a long profile backlog they used to arrive after the moment had passed.
                if (_recentQueue.TryDequeue(out next))
                {
                    _recentQueued.Remove(next.Id);
                    recentCheck = true;
                }
                else if (_queue.TryDequeue(out next, out _))
                {
                    // Stale duplicate entry (re-queued at a higher priority) — the newest one wins.
                    if (!_queuedPriority.Remove(next.Id)) continue;
                }
                else continue;
            }

            try
            {
                if (recentCheck) await ProcessRecentActivityAsync(next.Id, stoppingToken);
                else await ProcessAsync(next.Id, next.Name, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "Failed to build threat profile for {Name} ({Id}).", next.Name, next.Id);
            }
        }
    }

    /// <summary>Drops profiles nobody has asked about for a while, and stale recent-activity throttles.</summary>
    internal void TrimMemory(DateTime now, bool force = false)
    {
        if (!force && now < _nextTrimUtc) return;
        _nextTrimUtc = now + TrimInterval;
        foreach (var (id, profile) in _profiles)
        {
            if (now - profile.StatsFetchedUtc > MemoryLifetime) _profiles.TryRemove(id, out _);
        }

        lock (_queueGate)
        {
            foreach (var id in _recentRequestedUtc.Where(p => now - p.Value >= RecentActivityThrottle).Select(p => p.Key).ToList())
            {
                _recentRequestedUtc.Remove(id);
            }
        }
    }

    internal int CachedProfileCount => _profiles.Count;

    internal async Task ProcessAsync(long characterId, string name, CancellationToken cancellationToken)
    {
        if (!(await _settings.GetAsync<bool?>(EnabledSettingsKey, cancellationToken) ?? true)) return;
        var deepWanted = await _settings.GetAsync<bool?>(DeepAnalysisSettingsKey, cancellationToken) ?? true;
        var now = DateTime.UtcNow;

        if (!_profiles.TryGetValue(characterId, out var profile))
        {
            profile = await _store.GetProfileAsync(characterId, cancellationToken);
            if (profile is not null)
            {
                _profiles[characterId] = profile;
                ProfileUpdated?.Invoke(this, profile);
            }
        }

        if (profile is null || now - profile.StatsFetchedUtc >= StatsLifetime)
        {
            var stats = await _zkill.GetCharacterStatsAsync(characterId, cancellationToken);
            var character = await _esi.GetCharacterAsync(characterId, cancellationToken);
            var classification = ThreatClassifier.Classify(stats, [], [], character, id => _ships.GroupOf(id), now);
            // A failed zKill request retries in ~15 minutes instead of waiting out the full stats lifetime.
            var fetchedAt = stats is null ? now - StatsLifetime + TimeSpan.FromMinutes(15) : now;
            profile = Build(characterId, name, stats, character, classification, [], deepDone: false, deepAt: null, fetchedAt);
            await PublishAsync(profile, cancellationToken);
        }

        // Profiles from an older classifier are re-derived (killmails are cached, so this is mostly local work).
        var current = profile.SchemaVersion >= PilotThreatProfile.CurrentSchemaVersion;
        if (!deepWanted || (current && profile.DeepAnalysisComplete && now - profile.DeepFetchedUtc < DeepLifetime))
        {
            return;
        }

        if (profile.Stats is not { HasData: true })
        {
            // Nothing on the killboard: mark the deep pass done so we don't keep asking.
            await PublishAsync(Copy(profile, deepDone: true, deepAt: now), cancellationToken);
            return;
        }

        var killRefs = (await _zkill.GetKillmailRefsAsync(characterId, losses: false, cancellationToken)).Take(DeepKillCount).ToList();
        var lossRefs = (await _zkill.GetKillmailRefsAsync(characterId, losses: true, cancellationToken)).Take(DeepLossCount).ToList();
        var summaries = new List<KillmailSummary>();
        var oldest = now - TimeSpan.FromDays(ThreatClassifier.WideEvidenceDays);
        foreach (var list in new[] { killRefs, lossRefs })
        {
            // zKill lists newest first: once a mail is older than the widest evidence window, the rest are too.
            foreach (var reference in list)
            {
                var json = await LoadKillmailAsync(reference, cancellationToken);
                if (json is null) continue;
                var moduleGroups = reference.IsLoss ? await ResolveModuleGroupsAsync(json, cancellationToken) : new Dictionary<int, int>();
                var summary = ZkillParsing.Summarize(json, characterId, id => _ships.GroupOf(id),
                    id => moduleGroups.TryGetValue(id, out var g) ? g : null);
                if (summary is null) continue;
                summaries.Add(summary);
                if (summary.TimeUtc > DateTime.MinValue && summary.TimeUtc < oldest) break;
            }
        }

        await RecordCompanionsAsync(characterId, summaries, now, cancellationToken);

        var characterInfo = new CharacterPublicInfo
        {
            Name = profile.Name,
            BirthdayUtc = profile.BirthdayUtc,
            SecurityStatus = profile.SecurityStatus,
            CorporationId = profile.CorporationId,
            AllianceId = profile.AllianceId
        };
        var deepClassification = ThreatClassifier.Classify(profile.Stats, killRefs.Concat(lossRefs).ToList(), summaries,
            characterInfo, id => _ships.GroupOf(id), now);
        var deepProfile = Build(characterId, profile.Name, profile.Stats, characterInfo, deepClassification, summaries,
            deepDone: true, deepAt: now, profile.StatsFetchedUtc);
        await PublishAsync(deepProfile, cancellationToken);
    }

    /// <summary>
    /// Looks at the pilot's newest few kills and losses on zKill and keeps those from the last 3 hours (time, system,
    /// attackers, their side's size). These only say who they're flying with now (a loss: no one, until seen with them
    /// again); tags and capability are untouched.
    /// </summary>
    internal async Task ProcessRecentActivityAsync(long characterId, CancellationToken cancellationToken)
    {
        if (!(await _settings.GetAsync<bool?>(EnabledSettingsKey, cancellationToken) ?? true)) return;
        var profile = GetCached(characterId) ?? await _store.GetProfileAsync(characterId, cancellationToken);
        if (profile is null) return;

        var now = DateTime.UtcNow;
        var found = new List<RecentKillActivity>();
        foreach (var (losses, take) in new[] { (false, RecentActivityKills), (true, RecentActivityLosses) })
        {
            var refs = await _zkill.GetKillmailRefsAsync(characterId, losses, cancellationToken);
            foreach (var reference in refs.Take(take))
            {
                var json = await LoadKillmailAsync(reference, cancellationToken);
                if (json is null) continue;
                if (ZkillParsing.SummarizeActivity(json, characterId) is not { } activity) continue;
                // Newest first: one older than the window means the rest are too.
                if (now - activity.TimeUtc > RecentActivityWindow) break;
                found.Add(activity);
            }
        }

        var latest = GetCached(characterId) ?? profile;
        var merged = found.Concat(latest.RecentKills)
            .Where(k => now - k.TimeUtc <= RecentActivityWindow)
            .GroupBy(k => k.KillmailId).Select(g => g.First())
            .OrderByDescending(k => k.TimeUtc)
            .ToList();
        await PublishAsync(latest with { RecentKills = merged, RecentKillsCheckedUtc = now }, cancellationToken);
    }

    private async Task<string?> LoadKillmailAsync(ZkillKillmailRef reference, CancellationToken cancellationToken)
    {
        var json = await _store.GetKillmailJsonAsync(reference.KillmailId, cancellationToken);
        if (json is not null) return json;
        json = await _esi.GetKillmailJsonAsync(reference.KillmailId, reference.Hash, cancellationToken);
        if (json is not null)
        {
            await _store.SaveKillmailJsonAsync(reference.KillmailId, reference.Hash, json, cancellationToken);
        }

        return json;
    }

    private async Task<Dictionary<int, int>> ResolveModuleGroupsAsync(string killmailJson, CancellationToken cancellationToken)
    {
        var result = new Dictionary<int, int>();
        foreach (var typeId in ZkillParsing.VictimFittedTypeIds(killmailJson))
        {
            if (ZkillParsing.KnownModuleGroups.TryGetValue(typeId, out var known))
            {
                result[typeId] = known;
                continue;
            }

            var group = await _store.GetTypeGroupAsync(typeId, cancellationToken);
            if (group is null)
            {
                group = await _esi.GetTypeGroupAsync(typeId, cancellationToken);
                if (group is { } g) await _store.SaveTypeGroupAsync(typeId, g, cancellationToken);
            }

            if (group is { } resolved) result[typeId] = resolved;
        }

        return result;
    }

    private async Task RecordCompanionsAsync(long characterId, IReadOnlyList<KillmailSummary> summaries, DateTime now, CancellationToken cancellationToken)
    {
        // One row per other attacker per kill adds up fast (a blob kill alone is hundreds), so only recent kills count
        // and only the pilot's most frequent companions are kept.
        var coSightings = summaries
            .Where(s => !s.IsLoss && now - s.TimeUtc < CompanionWindow)
            .SelectMany(s => s.OtherAttackerCharacterIds.Where(other => other != characterId)
                .Select(other => new HostileCoSighting(characterId, other, s.TimeUtc, HostileSightingSource.Killmail)))
            .GroupBy(c => c.CharacterB)
            .OrderByDescending(g => g.Count()).ThenByDescending(g => g.Max(c => c.TimestampUtc))
            .Take(MaxCompanionsPerPilot)
            .SelectMany(g => g)
            .ToList();
        if (coSightings.Count > 0)
        {
            await _store.AddSightingsAsync([], coSightings, cancellationToken);
        }
    }

    private async Task PublishAsync(PilotThreatProfile profile, CancellationToken cancellationToken)
    {
        // A rebuilt profile keeps the recent-activity check it doesn't redo.
        if (profile.RecentKillsCheckedUtc is null && _profiles.TryGetValue(profile.CharacterId, out var previous)
            && previous.RecentKillsCheckedUtc is not null)
        {
            profile = profile with { RecentKills = previous.RecentKills, RecentKillsCheckedUtc = previous.RecentKillsCheckedUtc };
        }

        _profiles[profile.CharacterId] = profile;
        await _store.SaveProfileAsync(profile, cancellationToken);
        ProfileUpdated?.Invoke(this, profile);
    }

    private static bool IsFresh(PilotThreatProfile profile, bool deepWanted, DateTime now) =>
        now - profile.StatsFetchedUtc < StatsLifetime
        && (!deepWanted || (profile.DeepAnalysisComplete && now - profile.DeepFetchedUtc < DeepLifetime));

    internal static PilotThreatProfile Build(
        long characterId,
        string name,
        ZkillCharacterStats? stats,
        CharacterPublicInfo? character,
        ThreatClassification classification,
        IReadOnlyList<KillmailSummary> summaries,
        bool deepDone,
        DateTime? deepAt,
        DateTime statsFetchedUtc)
    {
        var killTimes = summaries.Where(s => !s.IsLoss && s.TimeUtc > DateTime.MinValue)
            .Select(s => s.TimeUtc).OrderByDescending(t => t).ToList();
        var score = ThreatScoreCalculator.Compute(new ThreatScoreInput(
            stats, classification, deepDone, summaries.Count, killTimes, DateTime.UtcNow));
        return new PilotThreatProfile
        {
            SchemaVersion = PilotThreatProfile.CurrentSchemaVersion,
            CharacterId = characterId,
            CapabilityScore = score.Score,
            RecentKillTimesUtc = killTimes,
            Name = string.IsNullOrWhiteSpace(character?.Name) ? name : character!.Name,
            CorporationId = character?.CorporationId ?? 0,
            AllianceId = character?.AllianceId,
            BirthdayUtc = character?.BirthdayUtc,
            SecurityStatus = character?.SecurityStatus,
            Archetypes = classification.Archetypes,
            Score = score.Score,
            Confidence = score.Confidence,
            Level = score.Level,
            Reasons = score.Reasons,
            Signals = classification.Signals,
            DeepKillmailCount = summaries.Count,
            EvidenceWindowDays = classification.EvidenceWindowDays,
            ArchetypeStrength = classification.Strength,
            TopShips = stats?.TopShips ?? [],
            TopSystems = stats?.TopSystems ?? [],
            ActivityByHour = stats?.ActivityByHour ?? [],
            KillsLast7Days = stats?.ActivePvpKills ?? 0,
            KillsLast90Days = stats?.KillsLast90Days ?? 0,
            ShipsDestroyed = stats?.ShipsDestroyed ?? 0,
            ShipsLost = stats?.ShipsLost ?? 0,
            DangerRatio = stats?.DangerRatio ?? 0,
            SoloRatio = classification.SoloRatio,
            MedianGangSize = classification.MedianGangSize,
            CynoFitSeen = classification.CynoFitSeen,
            BlackOpsDropShare = classification.BlackOpsDropShare,
            CapitalDropShare = classification.CapitalDropShare,
            LastKillmailUtc = summaries.Count == 0 ? null : summaries.Max(s => s.TimeUtc),
            LastLossUtc = summaries.Where(s => s.IsLoss && s.TimeUtc > DateTime.MinValue).Select(s => (DateTime?)s.TimeUtc).Max(),
            StatsFetchedUtc = statsFetchedUtc,
            DeepFetchedUtc = deepAt,
            DeepAnalysisComplete = deepDone,
            Stats = stats
        };
    }

    private static PilotThreatProfile Copy(PilotThreatProfile p, bool deepDone, DateTime deepAt) => p with
    {
        DeepAnalysisComplete = deepDone,
        DeepFetchedUtc = deepAt,
        SchemaVersion = PilotThreatProfile.CurrentSchemaVersion
    };
}
