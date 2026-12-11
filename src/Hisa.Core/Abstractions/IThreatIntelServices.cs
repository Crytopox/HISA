using Hisa.Core.Models;

namespace Hisa.Core.Abstractions;

public interface IHostileSightingStore
{
    Task InitializeAsync(CancellationToken cancellationToken = default);
    Task AddSightingsAsync(IReadOnlyList<HostileSighting> sightings, IReadOnlyList<HostileCoSighting> coSightings, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HostileSighting>> GetSightingsSinceAsync(DateTime sinceUtc, int limit, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HostileSighting>> GetCharacterSightingsAsync(long characterId, int limit, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<(long CharacterId, int Count)>> GetCompanionsAsync(long characterId, DateTime sinceUtc, int limit, CancellationToken cancellationToken = default);
    Task<int> PruneAsync(DateTime olderThanUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HostileCoSighting>> GetCoSightingsAmongAsync(IReadOnlyCollection<long> characterIds, DateTime sinceUtc, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HostileSighting>> GetSightingsForCharactersAsync(IReadOnlyCollection<long> characterIds, DateTime sinceUtc, int limit, CancellationToken cancellationToken = default);
    /// <summary>Everyone on killmails the tracker accepted (attackers and victim), for fleet rosters.</summary>
    Task AddParticipantsAsync(IReadOnlyList<KillmailParticipant> participants, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<KillmailParticipant>> GetParticipantsSinceAsync(DateTime sinceUtc, int limit, CancellationToken cancellationToken = default);

    Task<PilotThreatProfile?> GetProfileAsync(long characterId, CancellationToken cancellationToken = default);
    Task SaveProfileAsync(PilotThreatProfile profile, CancellationToken cancellationToken = default);
    Task<string?> GetKillmailJsonAsync(long killmailId, CancellationToken cancellationToken = default);
    Task SaveKillmailJsonAsync(long killmailId, string hash, string json, CancellationToken cancellationToken = default);
    Task<int?> GetTypeGroupAsync(int typeId, CancellationToken cancellationToken = default);
    Task SaveTypeGroupAsync(int typeId, int groupId, CancellationToken cancellationToken = default);
}

public interface IPilotProfileService
{
    /// <summary>Raised on a background thread whenever a profile is created or refined.</summary>
    event EventHandler<PilotThreatProfile>? ProfileUpdated;

    PilotThreatProfile? GetCached(long characterId);

    /// <summary>Queues the pilot for profiling; returns immediately. Higher priority runs first.</summary>
    void RequestProfile(long characterId, string name, int priority = 0);

    /// <summary>
    /// Queues a light zKill check of the pilot's last few kills (who they're flying with now), at low priority.
    /// Called when a pilot reappears after a gap; throttled per pilot.
    /// </summary>
    void RequestRecentActivity(long characterId, string name) { }

    /// <summary>Recomputes the score with live context (group seen with them, corroboration, watchlist) without refetching.</summary>
    ThreatScoreResult Rescore(PilotThreatProfile profile, Hisa.Core.ThreatIntel.ThreatSituation situation, DateTime nowUtc);
}

/// <summary>Pilots the user listed by hand: priority targets (FCs, droppers) and names to ignore.</summary>
public interface IThreatWatchlist
{
    /// <summary>Raised after the list changes (any thread).</summary>
    event EventHandler? Changed;

    IReadOnlyList<ThreatWatchEntry> Entries { get; }

    /// <summary>Entry matching the character id, or the name (case-insensitive) when the id is unknown.</summary>
    ThreatWatchEntry? Find(string? name, long? characterId);

    Task LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(IReadOnlyList<ThreatWatchEntry> entries, CancellationToken cancellationToken = default);

    /// <summary>Records the id seen for a watchlisted name, so killmails (which carry ids) match too.</summary>
    void LearnCharacterId(string name, long characterId);

    /// <summary>Corporation entry matching the id, or its ticker once that corp's ticker is known.</summary>
    ThreatWatchEntry? FindCorporation(long? corporationId) => null;
}

/// <summary>Public corporation lookups (name → id, id → ticker) for the corporation watchlist.</summary>
public interface IEveCorporationResolver
{
    Task<long?> ResolveIdByNameAsync(string corporationName, CancellationToken cancellationToken = default);
    Task<string?> GetTickerAsync(long corporationId, CancellationToken cancellationToken = default);
    /// <summary>The ticker if it was already looked up; never blocks.</summary>
    string? GetCachedTicker(long corporationId);
}

public interface IHostileTracker
{
    /// <summary>Raised on a background thread after sightings or profiles change.</summary>
    event EventHandler? Changed;

    /// <summary>Raised on a background thread for each pilot in a newly recorded intel line or killmail.</summary>
    event EventHandler<TrackedHostile>? SightingRecorded;

    IReadOnlyList<TrackedHostile> GetActiveHostiles(TimeSpan window);
    TrackedHostile? GetHostile(string name);
    Task<IReadOnlyList<HostileSighting>> GetHistoryAsync(long characterId, int limit, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HostileCompanion>> GetCompanionsAsync(long characterId, int limit, CancellationToken cancellationToken = default);

    /// <summary>Stargate graph used for movement estimates (empty until loaded).</summary>
    Hisa.Core.ThreatIntel.JumpGraph JumpGraph { get; }

    /// <summary>Groups inferred from co-sightings among currently active hostiles (recomputed in the background).</summary>
    IReadOnlyList<HostileGroupView> GetGroups();

    /// <summary>Every hostile unit once: each group, plus each pilot flying outside any group.</summary>
    IReadOnlyList<HostileGroupView> GetUnits() => GetGroups();

    /// <summary>Movement over the whole retention window, including frequently visited (likely staging) systems.</summary>
    Task<Hisa.Core.ThreatIntel.MovementSummary> GetLongTermMovementAsync(IReadOnlyCollection<long> characterIds, CancellationToken cancellationToken = default);
}
