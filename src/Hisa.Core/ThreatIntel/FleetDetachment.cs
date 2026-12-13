using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>What a part of a fleet away from its main body is doing there.</summary>
public enum DetachRole
{
    /// <summary>Several pilots holding a system near the fleet.</summary>
    Squad,
    /// <summary>Left behind on the fleet's path.</summary>
    Straggler,
    /// <summary>Ahead of the fleet, or in a scouting hull.</summary>
    Scout,
    /// <summary>Looks like the fleet's cyno.</summary>
    Cyno
}

/// <summary>Why a part of a fleet shows as its own entry under the fleet.</summary>
public sealed record Detachment(DetachRole Role, long SystemId, string SystemName, int Jumps, double Confidence, IReadOnlyList<string> Reasons)
{
    /// <summary>"Likely cyno for X, 6j ahead (78%)".</summary>
    public string Describe(string fleetName)
    {
        var what = Role switch
        {
            DetachRole.Cyno => $"Likely cyno for {fleetName}",
            DetachRole.Scout => $"Scout for {fleetName}",
            DetachRole.Straggler => $"Fell behind {fleetName}",
            _ => $"Split off {fleetName}"
        };
        var where = Role switch
        {
            DetachRole.Straggler => $"{Jumps}j behind",
            DetachRole.Scout or DetachRole.Cyno when Reasons.Contains(FleetDetachment.AheadReason) => $"{Jumps}j ahead",
            _ => $"{Jumps}j away"
        };
        return $"{what}, {where} ({Confidence:P0})";
    }
}

/// <summary>One unit of a fleet (a crew, gang or lone pilot) as the detachment sees it.</summary>
/// <param name="Evidence">The unit's sightings (any order).</param>
/// <param name="FlewWithFleet">They have a history with this fleet's pilots (a multi-day crew, or co-sighted before).</param>
public sealed record DetachPart(string UnitKey, IReadOnlyList<TrackedHostile> Members, HostileSighting Last,
    IReadOnlyList<HostileSighting> Evidence, bool FlewWithFleet = false);

public sealed record DetachedSquad(IReadOnlyList<string> UnitKeys, Detachment Detachment);

/// <param name="Main">Units with the main body (shown as the fleet).</param>
/// <param name="Detached">Units shown as their own entries under the fleet, grouped by where they are.</param>
/// <param name="Released">Units linked to the fleet but too far away, with too little evidence, to be part of it.</param>
public sealed record DetachResult(IReadOnlyList<string> Main, IReadOnlyList<DetachedSquad> Detached, IReadOnlyList<string> Released, long MainSystemId);

public sealed record DetachOptions
{
    /// <summary>Default reach of a detached part; farther needs evidence that it scouts or cynos for the fleet.</summary>
    public int NearJumps { get; init; } = 3;
    /// <summary>Farthest we look for a long-range scout or cyno.</summary>
    public int MaxJumps { get; init; } = 12;
    /// <summary>A part sighted within this long of the main body, in the same system, is with it.</summary>
    public TimeSpan WithMainWindow { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>How much later the fleet may be reported in a system and still count as there with a part (reports lag).</summary>
    public TimeSpan ArrivalLag { get; init; } = TimeSpan.FromMinutes(2);
    /// <summary>Only parts seen this recently (relative to the freshest part) vote for where the main body is.</summary>
    public TimeSpan FreshWindow { get; init; } = TimeSpan.FromMinutes(15);
    /// <summary>A part last seen this much before the main body is stale: assumed to have followed it.</summary>
    public TimeSpan StaleAfter { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>A part shows on its own after this many sightings away, or after it has been away this long.</summary>
    public int ConfirmSightings { get; init; } = 2;
    public TimeSpan ConfirmTime { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>The main body only moves to another system when that one holds this many times the pilots.</summary>
    public double MainSwitchRatio { get; init; } = 1.5;
}

/// <summary>
/// Splits a linked fleet into its main body and the parts away from it (scouts, stragglers, a squad holding a nearby
/// system), so each shows as its own entry under the fleet; parts that rejoin, or that the fleet moves to, merge back.
/// <para>A part is away only once it was seen somewhere the main body was not at that time, twice or for 5 minutes,
/// so a fleet on the move (with reports lagging behind it) does not shed entries. Within 1-3 jumps that is enough; farther
/// out, a part stays tied to the fleet only with evidence that it scouts or lights cynos for it, and the farther it is the
/// more evidence that takes (no hard cap). Without it the part is released and shows on its own.</para>
/// </summary>
public static class FleetDetachment
{
    public const string AheadReason = "ahead on the fleet's path";
    private static readonly HashSet<int> ScoutHulls =
    [
        EveShipGroups.CovertOps, EveShipGroups.Interceptor, EveShipGroups.ForceRecon, EveShipGroups.StealthBomber, EveShipGroups.BlackOps
    ];

    /// <param name="previousMainSystemId">Last pass's main system for this fleet, for hysteresis.</param>
    /// <param name="isFleetCyno">A member suspected as this fleet's cyno (cyno alt detector, "likely cyno" on its mails).</param>
    public static DetachResult Split(IReadOnlyList<DetachPart> parts, long? previousMainSystemId, Func<long, long, int, int?> distance,
        Func<long, int?>? shipGroupOf, Func<TrackedHostile, bool>? isFleetCyno, DateTime nowUtc, DetachOptions? options = null)
    {
        var o = options ?? new DetachOptions();
        if (parts.Count == 0) return new DetachResult([], [], [], 0);
        var newest = parts.Max(p => p.Last.TimestampUtc);
        var weights = parts.Where(p => p.Last.TimestampUtc >= newest - o.FreshWindow)
            .GroupBy(p => p.Last.SystemId)
            .Select(g => (System: g.Key, Weight: g.Sum(p => Math.Max(1, p.Members.Count)), Latest: g.Max(p => p.Last.TimestampUtc)))
            .OrderByDescending(x => x.Weight).ThenByDescending(x => x.Latest)
            .ToList();
        var main = weights[0].System;
        if (previousMainSystemId is { } prev && prev != main && weights.FirstOrDefault(w => w.System == prev) is { Weight: > 0 } kept
            && weights[0].Weight < kept.Weight * o.MainSwitchRatio)
        {
            main = prev;
        }

        var core = parts.Where(p => p.Last.SystemId == main).ToList();
        var coreSightings = core.SelectMany(p => p.Evidence.Append(p.Last)).ToList();
        var coreReports = coreSightings.Select(s => s.ReportKey).ToHashSet();
        var mainTime = core.Max(p => p.Last.TimestampUtc);
        // Where the main body came from: its last system before this one, to tell ahead from behind.
        var cameFrom = coreSightings.Where(s => s.SystemId != main && s.TimestampUtc <= mainTime)
            .OrderByDescending(s => s.TimestampUtc).Select(s => (long?)s.SystemId).FirstOrDefault();

        // With the fleet: in its report, or where the fleet was at about that time. The fleet showing up somewhere a part
        // was a few minutes earlier is the part scouting ahead, not the two together.
        bool WithMain(HostileSighting s) => coreReports.Contains(s.ReportKey)
            || coreSightings.Any(c => c.SystemId == s.SystemId
                                      && c.TimestampUtc - s.TimestampUtc <= o.ArrivalLag
                                      && s.TimestampUtc - c.TimestampUtc <= o.WithMainWindow);

        var mainKeys = core.Select(p => p.UnitKey).ToList();
        var released = new List<string>();
        var away = new List<(DetachPart Part, Detachment Detachment)>();
        foreach (var part in parts.Where(p => p.Last.SystemId != main))
        {
            var sightings = part.Evidence.Append(part.Last).DistinctBy(s => (s.ReportKey, s.SystemId)).OrderBy(s => s.TimestampUtc).ToList();
            var lastWith = sightings.LastOrDefault(WithMain);
            var awaySightings = sightings.Where(s => (lastWith is null || s.TimestampUtc > lastWith.TimestampUtc) && !WithMain(s)).ToList();
            var stale = part.Last.TimestampUtc < mainTime - o.StaleAfter;
            var confirmed = awaySightings.Count >= o.ConfirmSightings
                            || (awaySightings.Count > 0 && nowUtc - awaySightings[0].TimestampUtc >= o.ConfirmTime);
            if (stale || awaySightings.Count == 0 || !confirmed)
            {
                mainKeys.Add(part.UnitKey);
                continue;
            }

            var jumps = distance(part.Last.SystemId, main, o.MaxJumps);
            if (jumps is not > 0)
            {
                // Same system (unknown map) counts as with them; out of reach of any scout reading is on its own.
                if (jumps == 0) mainKeys.Add(part.UnitKey);
                else released.Add(part.UnitKey);
                continue;
            }

            var (evidence, reasons, role) = Evidence(part, main, cameFrom, jumps.Value, distance, shipGroupOf, isFleetCyno, o);
            if (jumps > o.NearJumps)
            {
                var needed = Needed(jumps.Value, o);
                if (evidence < needed)
                {
                    released.Add(part.UnitKey);
                    continue;
                }

                var confidence = Math.Clamp(0.55 + (evidence - needed), 0.5, 0.95);
                away.Add((part, new Detachment(role, part.Last.SystemId, part.Last.SystemName, jumps.Value, Math.Round(confidence, 2), reasons)));
            }
            else
            {
                var confidence = Math.Clamp(0.6 + 0.35 * evidence + 0.05 * Math.Min(3, awaySightings.Count - 1), 0.6, 0.95);
                away.Add((part, new Detachment(role, part.Last.SystemId, part.Last.SystemName, jumps.Value, Math.Round(confidence, 2), reasons)));
            }
        }

        var squads = away.GroupBy(a => a.Detachment.SystemId)
            .Select(g =>
            {
                var best = g.OrderByDescending(a => a.Detachment.Role).ThenByDescending(a => a.Detachment.Confidence).First().Detachment;
                var reasons = g.SelectMany(a => a.Detachment.Reasons).Distinct().ToList();
                return new DetachedSquad(g.Select(a => a.Part.UnitKey).OrderBy(k => k, StringComparer.Ordinal).ToList(),
                    best with { Reasons = reasons, Role = g.Count() > 1 && best.Role == DetachRole.Straggler ? DetachRole.Squad : best.Role });
            })
            .OrderBy(s => s.Detachment.Jumps)
            .ToList();
        return new DetachResult(mainKeys, squads, released, main);
    }

    /// <summary>Evidence (0-1) needed to keep a part this far out tied to the fleet: none within reach, then 0.3 at 4 jumps,
    /// 0.15 more per jump.</summary>
    public static double Needed(int jumps, DetachOptions? options = null)
    {
        var o = options ?? new DetachOptions();
        return jumps <= o.NearJumps ? 0 : 0.3 + 0.15 * (jumps - o.NearJumps - 1);
    }

    private static (double Evidence, IReadOnlyList<string> Reasons, DetachRole Role) Evidence(DetachPart part, long main, long? cameFrom,
        int jumps, Func<long, long, int, int?> distance, Func<long, int?>? shipGroupOf, Func<TrackedHostile, bool>? isFleetCyno, DetachOptions o)
    {
        var reasons = new List<string>();
        var score = 0.0;
        var cyno = part.Members.Any(m => isFleetCyno?.Invoke(m) == true)
                   || part.Evidence.Any(s => s.KillmailRole == "likely cyno");
        if (cyno)
        {
            score += 0.45;
            reasons.Add("looks like their cyno");
        }
        else if (part.Members.Any(m => m.Profile?.CynoFitSeen == true))
        {
            score += 0.15;
            reasons.Add("has fitted cynos before");
        }

        var hull = shipGroupOf is null ? null
            : part.Members.Select(m => m.LastSighting.ShipTypeId).OfType<int>().Select(t => shipGroupOf(t)).FirstOrDefault(g => g is { } x && ScoutHulls.Contains(x));
        if (hull is not null)
        {
            score += 0.35;
            reasons.Add("in a scouting hull");
        }

        var ahead = false;
        var behind = false;
        if (cameFrom is { } from && distance(from, part.Last.SystemId, o.MaxJumps + 1) is { } fromThere)
        {
            ahead = fromThere > jumps;
            behind = fromThere < jumps;
        }

        if (ahead)
        {
            score += 0.2;
            reasons.Add(AheadReason);
        }

        if (part.FlewWithFleet)
        {
            score += 0.2;
            reasons.Add("flies with them");
        }

        var role = cyno ? DetachRole.Cyno
            : hull is not null || ahead ? DetachRole.Scout
            : behind ? DetachRole.Straggler
            : DetachRole.Squad;
        if (behind && role == DetachRole.Straggler) reasons.Add("behind on the fleet's path");
        return (Math.Min(1, score), reasons, role);
    }
}
