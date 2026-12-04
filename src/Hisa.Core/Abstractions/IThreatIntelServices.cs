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

    /// <summary>Recomputes a score with live context (e.g. sightings nearby) without refetching.</summary>
    ThreatScoreResult Rescore(PilotThreatProfile profile, int recentLocalSightings, DateTime nowUtc);
}

public interface IHostileTracker
{
    /// <summary>Raised on a background thread after sightings or profiles change.</summary>
    event EventHandler? Changed;

    IReadOnlyList<TrackedHostile> GetActiveHostiles(TimeSpan window);
    TrackedHostile? GetHostile(string name);
    Task<IReadOnlyList<HostileSighting>> GetHistoryAsync(long characterId, int limit, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<HostileCompanion>> GetCompanionsAsync(long characterId, int limit, CancellationToken cancellationToken = default);

    /// <summary>Stargate graph used for movement estimates (empty until loaded).</summary>
    Hisa.Core.ThreatIntel.JumpGraph JumpGraph { get; }

    /// <summary>Groups inferred from co-sightings among currently active hostiles (recomputed in the background).</summary>
    IReadOnlyList<HostileGroupView> GetGroups();

    /// <summary>Movement over the whole retention window, including frequently visited (likely staging) systems.</summary>
    Task<Hisa.Core.ThreatIntel.MovementSummary> GetLongTermMovementAsync(IReadOnlyCollection<long> characterIds, CancellationToken cancellationToken = default);
}
