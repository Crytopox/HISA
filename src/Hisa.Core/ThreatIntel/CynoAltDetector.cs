using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>An active hot-drop pilot or group a cyno alt could be working for.</summary>
public sealed record HotDropAnchor(
    string Name,
    long? GroupKey,
    IReadOnlySet<long> MemberIds,
    IReadOnlySet<long> CorporationIds,
    IReadOnlySet<long> AllianceIds,
    HostileSighting LastSighting);

/// <summary>
/// Flags young, low-killboard pilots who show up with, or right next to, an active hot-drop pilot or group. This is a
/// guess: covert cynos usually stay cloaked and never reach intel, so it only catches the visible ones.
/// </summary>
public static class CynoAltDetector
{
    public static readonly TimeSpan AnchorActiveWindow = TimeSpan.FromMinutes(90);
    public static readonly TimeSpan ProximityWindow = TimeSpan.FromMinutes(30);
    public const int ProximityJumps = 3;
    public const int AffiliationJumps = 10;
    private static readonly TimeSpan YoungCharacterAge = TimeSpan.FromDays(180);
    private const int LowKillCount = 20;

    private const ThreatArchetype DropperArchetypes = ThreatArchetype.HotDropper | ThreatArchetype.BlackOps;

    public static bool IsDropper(PilotThreatProfile? profile) => profile is not null && (profile.Archetypes & DropperArchetypes) != 0;

    /// <summary>Young character with little killboard history, or one already seen losing a cyno-fit ship.</summary>
    public static bool IsCandidate(PilotThreatProfile profile, DateTime nowUtc)
    {
        if (IsDropper(profile)) return false;
        var young = (profile.Archetypes & ThreatArchetype.NewCharacter) != 0
                    || profile.BirthdayUtc is { } birthday && nowUtc - birthday < YoungCharacterAge;
        return young && (profile.ShipsDestroyed < LowKillCount || profile.CynoFitSeen);
    }

    public static CynoSuspicion? Evaluate(
        PilotThreatProfile profile,
        HostileSighting candidateLast,
        IReadOnlySet<long> coSightedWith,
        IEnumerable<HotDropAnchor> anchors,
        JumpGraph graph,
        DateTime nowUtc)
    {
        if (!IsCandidate(profile, nowUtc)) return null;

        CynoSuspicion? best = null;
        var bestRank = -1;
        foreach (var anchor in anchors)
        {
            if (nowUtc - anchor.LastSighting.TimestampUtc > AnchorActiveWindow) continue;
            if (anchor.MemberIds.Contains(profile.CharacterId)) continue;

            var evidence = new List<string>();
            var hops = graph.Distance(candidateLast.SystemId, anchor.LastSighting.SystemId, AffiliationJumps);
            var gap = (candidateLast.TimestampUtc - anchor.LastSighting.TimestampUtc).Duration();

            var coSighted = anchor.MemberIds.Overlaps(coSightedWith);
            if (coSighted) evidence.Add($"seen together with {anchor.Name}");

            var affiliated = (profile.AllianceId is { } alliance && anchor.AllianceIds.Contains(alliance))
                             || (profile.CorporationId is >= 2_000_000 && anchor.CorporationIds.Contains(profile.CorporationId));
            var affiliatedNearby = affiliated && hops is not null && gap <= AnchorActiveWindow;
            if (affiliatedNearby) evidence.Add($"same corp/alliance as {anchor.Name}, {hops}j away");

            var near = hops is { } h && h <= ProximityJumps && gap <= ProximityWindow;
            if (near && !affiliatedNearby) evidence.Add($"{hops}j from {anchor.Name} within {(int)gap.TotalMinutes}m");

            if (evidence.Count == 0) continue;
            var strong = coSighted || affiliatedNearby;
            if (profile.CynoFitSeen) evidence.Add("has lost a cyno-fit ship");
            var age = profile.BirthdayUtc is { } b ? $"{Math.Max(0, (int)(nowUtc - b).TotalDays)} days old" : "young character";
            evidence.Add($"{age}, {profile.ShipsDestroyed} kills");

            // Prefer strong links, then the closest anchor.
            var rank = (strong ? 1000 : 0) + (AffiliationJumps - (hops ?? AffiliationJumps));
            if (rank <= bestRank) continue;
            bestRank = rank;
            best = new CynoSuspicion(anchor.Name, anchor.GroupKey,
                strong ? CynoSuspicionStrength.Strong : CynoSuspicionStrength.Weak, evidence);
        }

        return best;
    }
}
