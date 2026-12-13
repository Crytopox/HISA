namespace Hisa.Core.Models;

public enum HostileSightingSource
{
    Intel = 0,
    Killmail = 1
}

/// <summary>One observation of a hostile pilot: a confirmed name in an intel line, or a killmail participant.</summary>
public sealed record HostileSighting
{
    public long? CharacterId { get; init; }
    public required string Name { get; init; }
    public required long SystemId { get; init; }
    public string SystemName { get; init; } = string.Empty;
    public required DateTime TimestampUtc { get; init; }
    public required HostileSightingSource Source { get; init; }
    /// <summary>The intel report dedupe key or killmail id, so the same line is never recorded twice.</summary>
    public required string ReportKey { get; init; }
    public int? ShipTypeId { get; init; }
    /// <summary>The hostile count the report claims (intel "+3", or killmail attacker count).</summary>
    public int ReportedCount { get; init; }
    /// <summary>Who posted the intel line (null for killmails), so one scout repeating a name counts once.</summary>
    public string? Reporter { get; init; }
    public long? KillmailId { get; init; }
    public bool IsVictim { get; init; }
    /// <summary>Why a killmail-only pilot was recorded ("final blow", "Black Ops", "capital", "likely cyno").</summary>
    public string? KillmailRole { get; init; }
    /// <summary>Killmail attackers on this pilot's side (same alliance, or corp): their gang, not the whole blob.</summary>
    public int? AlliedCount { get; init; }

    /// <summary>The gang size this sighting supports: allied count on killmails, the reported count otherwise.</summary>
    public int GangSize => AlliedCount is > 0 ? AlliedCount.Value : ReportedCount;
}

/// <summary>Two pilots seen together (same intel line or same killmail attacker list).</summary>
/// <param name="EventSize">Pilots named on that report or on that side of the mail, when the store knows it (0 = unknown).
/// Being one of 40 on a blob's killmail says far less about who someone flies with than being one of 5.</param>
public sealed record HostileCoSighting(long CharacterA, long CharacterB, DateTime TimestampUtc, HostileSightingSource Source, int EventSize = 0);

[Flags]
public enum ThreatArchetype
{
    None = 0,
    Solo = 1 << 0,
    SmallGang = 1 << 1,
    NanoGang = 1 << 2,
    MediumGang = 1 << 3,
    LargeFleet = 1 << 4,
    HotDropper = 1 << 5,
    BlackOps = 1 << 6,
    CynoAlt = 1 << 7,
    Explorer = 1 << 8,
    Hunter = 1 << 9,
    Capital = 1 << 10,
    Ganker = 1 << 11,
    Pve = 1 << 12,
    Inactive = 1 << 13,
    NewCharacter = 1 << 14,
    MiningHunter = 1 << 15,
    /// <summary>Fights alongside capitals without signs of lighting cynos: scored lightly, never shown.</summary>
    CapitalSupport = 1 << 16
}

public enum ThreatLevel
{
    Unknown = 0,
    Low = 1,
    Medium = 2,
    High = 3,
    Critical = 4
}

public sealed record ZkillTopEntry(long Id, string Name, int Kills);

/// <summary>Parsed zKillboard /api/stats/characterID/{id}/ response.</summary>
public sealed class ZkillCharacterStats
{
    public int ShipsDestroyed { get; init; }
    public int ShipsLost { get; init; }
    public int SoloKills { get; init; }
    public int SoloLosses { get; init; }
    public int DangerRatio { get; init; }
    public int GangRatio { get; init; }
    public double IskDestroyed { get; init; }
    /// <summary>Kills in the last 7 days (zKill "activepvp").</summary>
    public int ActivePvpKills { get; init; }
    public int KillsLast90Days { get; init; }
    public IReadOnlyList<ZkillTopEntry> TopShips { get; init; } = [];
    public IReadOnlyList<ZkillTopEntry> TopSystems { get; init; } = [];
    /// <summary>Kill counts per UTC hour (24 buckets), summed over the week.</summary>
    public IReadOnlyList<int> ActivityByHour { get; init; } = [];
    public bool HasData => ShipsDestroyed > 0 || ShipsLost > 0;
}

/// <summary>An entry from zKill's kills/losses list: id + hash + zkb labels, without the ESI body.</summary>
public sealed class ZkillKillmailRef
{
    public required long KillmailId { get; init; }
    public required string Hash { get; init; }
    public bool IsLoss { get; init; }
    public bool Solo { get; init; }
    public bool Npc { get; init; }
    public decimal TotalValue { get; init; }
    public IReadOnlyList<string> Labels { get; init; } = [];
}

/// <summary>A recent kill or loss looked up on zKill, reduced to who the pilot was flying with.</summary>
/// <param name="Allied">Attackers on the pilot's side (same alliance, or corp), the pilot included.</param>
public sealed record RecentKillActivity(long KillmailId, DateTime TimeUtc, long SystemId, int Attackers, int Allied, bool IsLoss);

/// <summary>A roam that is over: shown as context ("earlier roam · 2h ago in Thera: ~40 pilots, 12 kills, 43 lost").</summary>
public sealed record PreviousRoam
{
    public required DateTime StartUtc { get; init; }
    public required DateTime EndUtc { get; init; }
    public string? SystemName { get; init; }
    public int PeakSize { get; init; }
    public int Kills { get; init; }
    public int Lost { get; init; }
    public IReadOnlyList<RosterMember> LostMembers { get; init; } = [];
}

/// <summary>What the classifier needs from one full ESI killmail, seen from the profiled pilot.</summary>
public sealed class KillmailSummary
{
    public required long KillmailId { get; init; }
    public DateTime TimeUtc { get; init; }
    public long SystemId { get; init; }
    public bool IsLoss { get; init; }
    public int? PilotShipTypeId { get; init; }
    public int? PilotShipGroupId { get; init; }
    public int AttackerCount { get; init; }
    public IReadOnlyList<int> AttackerShipGroupIds { get; init; } = [];
    /// <summary>Bridge-capable Black Ops attackers other than the pilot (the CONCORD Marshal doesn't count).</summary>
    public int BlackOpsAttackers { get; init; }
    /// <summary>Capital attackers other than the pilot.</summary>
    public int CapitalAttackers { get; init; }
    /// <summary>The victim was a structure (Upwell, POS, customs office), not a ship.</summary>
    public bool VictimIsStructure { get; init; }
    public IReadOnlyList<long> OtherAttackerCharacterIds { get; init; } = [];
    public bool VictimFitCyno { get; init; }
    public bool VictimFitCovertCyno { get; init; }
    public bool VictimFitExploration { get; init; }
    public int? VictimShipTypeId { get; init; }
    public int? VictimShipGroupId { get; init; }
}

public sealed class CharacterPublicInfo
{
    public string Name { get; init; } = string.Empty;
    public DateTime? BirthdayUtc { get; init; }
    public double? SecurityStatus { get; init; }
    public long CorporationId { get; init; }
    public long? AllianceId { get; init; }
    /// <summary>Corporation changes in the last 365 days.</summary>
    public int RecentCorporationChanges { get; init; }
    public bool InNpcCorporation => CorporationId is >= 1_000_000 and < 2_000_000;
}

public sealed class ThreatClassification
{
    public ThreatArchetype Archetypes { get; init; }
    public double? SoloRatio { get; init; }
    public double? MedianGangSize { get; init; }
    public bool CynoFitSeen { get; init; }
    public bool CovertCynoFitSeen { get; init; }
    public double BlackOpsDropShare { get; init; }
    public double CapitalDropShare { get; init; }
    /// <summary>Days of killmails the behaviour tags were judged on (14, or 30 when sparse); 0 without a deep pass.</summary>
    public int EvidenceWindowDays { get; init; }
    public int EvidenceKillmails { get; init; }
    /// <summary>How solid each tag's evidence is (0.5–1); tags without an entry count as 1.</summary>
    public IReadOnlyDictionary<ThreatArchetype, double> Strength { get; init; } = new Dictionary<ThreatArchetype, double>();
    public IReadOnlyList<string> Signals { get; init; } = [];
}

public sealed record ThreatScoreResult(int Score, double Confidence, ThreatLevel Level, IReadOnlyList<string> Reasons);

public sealed record PilotThreatProfile
{
    /// <summary>Bumped when classification changes, so cached profiles are re-derived.</summary>
    public const int CurrentSchemaVersion = 4;

    public int SchemaVersion { get; init; }
    public required long CharacterId { get; init; }
    public string Name { get; init; } = string.Empty;
    public long CorporationId { get; init; }
    public long? AllianceId { get; init; }
    public DateTime? BirthdayUtc { get; init; }
    public double? SecurityStatus { get; init; }
    public ThreatArchetype Archetypes { get; init; }
    /// <summary>Final score: capability adjusted for what is being seen right now.</summary>
    public int Score { get; init; }
    /// <summary>Killboard-only score (0–60), before live sightings are taken into account.</summary>
    public int CapabilityScore { get; init; }
    public double Confidence { get; init; }
    public ThreatLevel Level { get; init; }
    public IReadOnlyList<string> Reasons { get; init; } = [];
    /// <summary>Times of the pilot's recent kills from the deep pass, for "active today / last hours".</summary>
    public IReadOnlyList<DateTime> RecentKillTimesUtc { get; init; } = [];
    /// <summary>Classifier observations ("Lost a ship with a covert cyno fitted"), shown under the score.</summary>
    public IReadOnlyList<string> Signals { get; init; } = [];
    public int DeepKillmailCount { get; init; }
    /// <summary>Days of killmails the tags were judged on (14, or 30 when sparse); 0 before the deep pass.</summary>
    /// <summary>Kills and losses from zKill in the last few hours, checked when the pilot reappears after a gap.</summary>
    public IReadOnlyList<RecentKillActivity> RecentKills { get; init; } = [];
    public DateTime? RecentKillsCheckedUtc { get; init; }
    public IReadOnlyDictionary<ThreatArchetype, double> ArchetypeStrength { get; init; } = new Dictionary<ThreatArchetype, double>();
    public int EvidenceWindowDays { get; init; }
    public IReadOnlyList<ZkillTopEntry> TopShips { get; init; } = [];
    public IReadOnlyList<ZkillTopEntry> TopSystems { get; init; } = [];
    public IReadOnlyList<int> ActivityByHour { get; init; } = [];
    public int KillsLast7Days { get; init; }
    public int KillsLast90Days { get; init; }
    public int ShipsDestroyed { get; init; }
    public int ShipsLost { get; init; }
    public int DangerRatio { get; init; }
    public double? SoloRatio { get; init; }
    public double? MedianGangSize { get; init; }
    public bool CynoFitSeen { get; init; }
    public double BlackOpsDropShare { get; init; }
    public double CapitalDropShare { get; init; }
    public DateTime? LastKillmailUtc { get; init; }
    /// <summary>Their newest loss on zKill (from the deep pass), wherever it was: a death ends who they were flying with.</summary>
    public DateTime? LastLossUtc { get; init; }
    public DateTime StatsFetchedUtc { get; init; }
    public DateTime? DeepFetchedUtc { get; init; }
    public bool DeepAnalysisComplete { get; init; }
    /// <summary>Raw inputs kept so the score can be recomputed (e.g. "active now") without refetching.</summary>
    public ZkillCharacterStats? Stats { get; init; }
}

/// <summary>Pilot shown in the Threat Tracker: profile (when known) plus latest sighting state.</summary>
public sealed class TrackedHostile
{
    public required string Name { get; init; }
    public long? CharacterId { get; init; }
    public PilotThreatProfile? Profile { get; init; }
    public required HostileSighting LastSighting { get; init; }
    public int SightingsLast24Hours { get; init; }
    public IReadOnlyList<HostileSighting> RecentSightings { get; init; } = [];
    /// <summary>Legs between recent sightings (last 24h); null until computed.</summary>
    public Hisa.Core.ThreatIntel.MovementSummary? Movement { get; init; }
    /// <summary>Key of the inferred group this pilot belongs to, if any.</summary>
    public long? GroupKey { get; init; }
    /// <summary>Set when the pilot is on the user's watchlist.</summary>
    public ThreatWatchEntry? Watch { get; init; }
    /// <summary>Set when the pilot looks like a cyno alt for an active hot-drop pilot or group.</summary>
    public CynoSuspicion? CynoSuspect { get; init; }
    public Hisa.Core.ThreatIntel.CampInfo? Camp { get; init; }
    /// <summary>The group size the score used for this pilot ("+N with them").</summary>
    public int ObservedGroupSize { get; init; } = 1;
    /// <summary>Where <see cref="ObservedGroupSize"/> comes from ("killmail 25m ago, 6 on their side"), for the UI.</summary>
    public string GroupSizeSource { get; init; } = string.Empty;
    /// <summary>Seen in a capital hull in the last 45 minutes.</summary>
    public bool InCapital { get; init; }
}

public enum ThreatWatchMode
{
    /// <summary>Always treated as a high threat; can trigger "Threat sighting" alerts.</summary>
    Priority = 0,
    /// <summary>Never profiled or scored (false-positive names, friendlies).</summary>
    Ignore = 1
}

public enum ThreatWatchKind
{
    Pilot = 0,
    /// <summary>Every member of a corporation, entered by full name or ticker.</summary>
    Corporation = 1
}

/// <summary>A pilot or corporation the user listed by hand (known FCs, droppers, or names to ignore).</summary>
public sealed class ThreatWatchEntry
{
    public required string Name { get; set; }
    public ThreatWatchKind Kind { get; set; } = ThreatWatchKind.Pilot;
    public long? CharacterId { get; set; }
    public long? CorporationId { get; set; }
    public string? Ticker { get; set; }
    public bool IsCorporation => Kind == ThreatWatchKind.Corporation;
    public string Label { get; set; } = string.Empty;
    public string Note { get; set; } = string.Empty;
    public ThreatWatchMode Mode { get; set; } = ThreatWatchMode.Priority;
}

public enum CynoSuspicionStrength
{
    Weak = 0,
    Strong = 1
}

/// <summary>Why a young pilot looks like the cyno for a known hot-drop pilot or group.</summary>
public sealed record CynoSuspicion(string LinkedTo, long? LinkedGroupKey, CynoSuspicionStrength Strength, IReadOnlyList<string> Evidence);

/// <summary>A pilot seen together with a tracked hostile (same intel line or killmail), with how often.</summary>
public sealed record HostileCompanion(long CharacterId, string Name, int TimesSeenTogether);

/// <summary>Per-system threat summary used by the map badge.</summary>
public sealed record SystemThreatSummary(int Score, ThreatLevel Level, ThreatArchetype Archetypes, string TopPilotName)
{
    /// <summary>The group the top pilot belongs to, when it is the bigger threat.</summary>
    public string? GroupName { get; init; }
    public int GroupSize { get; init; }
    public Hisa.Core.ThreatIntel.CampInfo? Camp { get; init; }
    /// <summary>Compact "Critical · Small gang · camping 35m" line (no names).</summary>
    public string Description { get; init; } = string.Empty;
    /// <summary>Score and level per pilot reported here, for the chips next to each name.</summary>
    public IReadOnlyDictionary<string, (int Score, ThreatLevel Level)> PilotScores { get; init; } =
        new Dictionary<string, (int, ThreatLevel)>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>One stop on a hostile's trail as drawn on the map.</summary>
public sealed record ThreatTrailPoint(long SystemId, DateTime TimestampUtc)
{
    /// <summary>A system the hostile was reported in (false = a gate on the route between two reports).</summary>
    public bool IsStop { get; init; } = true;
    /// <summary>1-based order of the stop along the trail; 0 for pass-through systems.</summary>
    public int StopNumber { get; init; }
}

/// <summary>A group of hostiles repeatedly seen together, with its combined movement and threat.</summary>
public sealed class HostileGroupView
{
    public required long Key { get; init; }
    /// <summary>Stable row key: "g:{Key}" for groups, "p:{name}" for a pilot tracked on their own.</summary>
    public string UnitKey { get; init; } = string.Empty;
    /// <summary>A single pilot with no group, listed alongside groups so every hostile unit is tracked once.</summary>
    public bool IsSolo { get; init; }
    /// <summary>Members seen in a capital hull in the last 45 minutes.</summary>
    public int CapitalsNow { get; init; }
    /// <summary>Unique pilots built up from the killmails this group appears on, with losses.</summary>
    public RosterView? Roster { get; init; }
    public required string Name { get; init; }
    /// <summary>Best guess at the group's FC/leader (see <see cref="Hisa.Core.ThreatIntel.GroupLeader"/>); null for a solo pilot.</summary>
    public Hisa.Core.ThreatIntel.GroupLeaderPick? Leader { get; init; }
    /// <summary>Usual members who are elsewhere right now, with why (see <see cref="Hisa.Core.ThreatIntel.GroupPresence"/>).</summary>
    public IReadOnlyDictionary<string, string> SplitOff { get; init; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    public required IReadOnlyList<TrackedHostile> ActiveMembers { get; init; }
    public IReadOnlyList<Hisa.Core.ThreatIntel.GroupMember> AllMembers { get; init; } = [];
    /// <summary>Best guess at the group's size: max of members seen and the largest count reported with them recently.</summary>
    public int EstimatedSize { get; init; }
    /// <summary>Members seen in the last 2h near the group's last system: the size that counts right now.</summary>
    public int ActiveSize { get; init; }
    /// <summary>Tracked members actually seen near the group's last system in the last 2h.</summary>
    public int TogetherNow { get; init; }
    public long? DominantCorporationId { get; init; }
    public long? DominantAllianceId { get; init; }
    public IReadOnlyList<(int ShipTypeId, int Count)> Doctrine { get; init; } = [];
    public int MaxScore { get; init; }
    public ThreatLevel Level { get; init; }
    public ThreatArchetype Archetypes { get; init; }
    /// <summary>Tags only a minority of members carry ("1 member tagged Hot dropper: Name").</summary>
    public IReadOnlyList<string> MemberTagNotes { get; init; } = [];
    /// <summary>The roam going on now (null once it has gone quiet for 2h).</summary>
    public Hisa.Core.ThreatIntel.RoamSession? Session { get; init; }
    /// <summary>The roam before this one, within the last day.</summary>
    public PreviousRoam? PreviousRoam { get; init; }
    /// <summary>How sure we are they're still together: 1 when just seen, fading to 0 at 2h.</summary>
    public double TogetherConfidence { get; init; } = 1;
    /// <summary>Members seen during the current roam.</summary>
    public IReadOnlyList<TrackedHostile> SessionMembers { get; init; } = [];
    public double Cohesion { get; init; }
    public required HostileSighting LastSighting { get; init; }
    public Hisa.Core.ThreatIntel.MovementSummary Movement { get; init; } = new();
    /// <summary>Ordered trail (oldest first) of the group's sightings over the last 24h, one point per system visit.</summary>
    public IReadOnlyList<HostileSighting> Trail { get; init; } = [];
    public Hisa.Core.ThreatIntel.CampInfo? Camp { get; init; }
    /// <summary>Lower and upper bound of the size right now: what is confirmed (roster, members together) up to the largest
    /// fresh report.</summary>
    public SizeRange SizeRange { get; init; }

    // Fleet linking (see Hisa.Core.ThreatIntel.FleetLinker). Set by the tracker after the unit is built, before it is
    // published; read-only from then on.

    /// <summary>The fleet this unit belongs to: "f:..." for a fleet of several units, else the unit's own key.</summary>
    public string? FleetKey { get; set; }
    /// <summary>Unit keys of the crews and pilots merged into this fleet view (empty for an unmerged unit).</summary>
    public IReadOnlyList<string> MergedFrom { get; set; } = [];
    /// <summary>The merged units' own views, as they were before merging.</summary>
    public IReadOnlyList<HostileGroupView> MergedUnits { get; set; } = [];
    /// <summary>When each merged unit joined the fleet.</summary>
    public IReadOnlyDictionary<string, DateTime> MergeTimesUtc { get; set; } = new Dictionary<string, DateTime>();
    /// <summary>The weakest link holding the merged fleet together (0-1).</summary>
    public double MergeConfidence { get; set; }
    public IReadOnlyList<string> MergeReasons { get; set; } = [];
    /// <summary>Units of the same alliance that may be with this one, not yet merged.</summary>
    public IReadOnlyList<Hisa.Core.ThreatIntel.FleetPossibleLink> PossibleLinks { get; set; } = [];
    /// <summary>Other alliances fighting on the same side ("fighting alongside"); never merged.</summary>
    public IReadOnlyList<Hisa.Core.ThreatIntel.FleetAlliedHint> AlliedHints { get; set; } = [];
    public bool IsMergedFleet => MergedFrom.Count > 0;
    /// <summary>Set on a part of a fleet away from its main body (scout, straggler, squad): the fleet entry's unit key.</summary>
    public string? ParentKey { get; set; }
    /// <summary>Why this part shows apart from its fleet (see <see cref="Hisa.Core.ThreatIntel.FleetDetachment"/>).</summary>
    public Hisa.Core.ThreatIntel.Detachment? Detachment { get; set; }
    /// <summary>Linked to a fleet but too far from it, with too little evidence, to count as part of it.</summary>
    public string? ReleasedFrom { get; set; }
    /// <summary>The ships in <see cref="Doctrine"/> by hull class, largest first ("Destroyers 140").</summary>
    public IReadOnlyList<(string Class, int Count)> HullClasses { get; init; } = [];
}

/// <summary>A size known to lie between two bounds.</summary>
public readonly record struct SizeRange(int Min, int Max)
{
    public override string ToString() => Min == Max ? $"{Min}" : $"{Min}-{Max}";
}

/// <summary>One pilot on a killmail HISA saw live (attackers and the victim).</summary>
public sealed record KillmailParticipant(
    long KillmailId,
    long CharacterId,
    string? Name,
    long? CorporationId,
    long? AllianceId,
    int? ShipTypeId,
    bool IsVictim,
    long SystemId,
    DateTime TimestampUtc);

public enum RosterStatus
{
    Active,
    Lost,
    Gone
}

/// <summary>A pilot on a fleet's roster: when they were first/last seen on its killmails and whether they died.</summary>
public sealed record RosterMember(
    long CharacterId,
    string? Name,
    DateTime FirstSeenUtc,
    DateTime LastSeenUtc,
    int? LastShipTypeId,
    int KillmailsSeen,
    DateTime? DiedAtUtc,
    bool DiedInPod,
    RosterStatus Status);

/// <summary>A fleet's roster from its killmails: who is known, who is still active, who was lost.</summary>
public sealed class RosterView
{
    public IReadOnlyList<RosterMember> Members { get; init; } = [];
    public int Known => Members.Count;
    public int Active => Members.Count(m => m.Status == RosterStatus.Active);
    public int Lost => Members.Count(m => m.Status == RosterStatus.Lost);
    public int LostShips => Members.Count(m => m.Status == RosterStatus.Lost && !m.DiedInPod);
    public int LostPods => Members.Count(m => m.Status == RosterStatus.Lost && m.DiedInPod);
    /// <summary>Allied pilots on the fleet's latest killmail, how many were already known and how many are new.</summary>
    public int LastMailTotal { get; init; }
    public int LastMailKnown { get; init; }
    public int LastMailNew => LastMailTotal - LastMailKnown;
    public DateTime? LastMailUtc { get; init; }
    public int KillmailCount { get; init; }
    /// <summary>The fleet's kills: each killmail once.</summary>
    public IReadOnlyList<long> KillmailIds { get; init; } = [];
    /// <summary>Its losses: each loss killmail once (a pilot dying twice is two losses).</summary>
    public IReadOnlyList<long> LossKillmailIds { get; init; } = [];
    /// <summary>Pilots currently counted in the fleet: active and not lost.</summary>
    public int StrengthNow => Active;
}
