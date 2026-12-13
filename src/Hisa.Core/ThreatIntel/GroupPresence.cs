using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Members of an inferred group who are flying together right now, around one place.</summary>
/// <param name="Anchor">Where the gang is: the newest sighting of any of its members.</param>
/// <param name="Members">Members whose latest sighting is near the anchor in space and time.</param>
public sealed record NowGang(HostileSighting Anchor, IReadOnlyList<TrackedHostile> Members);

/// <summary>Who in an inferred group is flying with whom now.</summary>
/// <param name="Gangs">Gangs of 2+ members, newest first. Usually one; two when the group is out in two places at once.</param>
/// <param name="Away">Members with fresh evidence who are with none of the gangs: dead since they were last with the
/// others, or seen alone too far from everyone. Value: why, for the UI. Members not seen in the last
/// <see cref="GroupPresence.Window"/> are in neither list: they are only "usually flies with".</param>
public sealed record GroupPresenceResult(IReadOnlyList<NowGang> Gangs, IReadOnlyDictionary<string, string> Away)
{
    public static GroupPresenceResult Empty { get; } = new([], new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase));
}

/// <summary>
/// Decides who in an inferred group is flying together now. Groups come from pilots seen together over days; that says
/// who they usually fly with, not who they are with tonight. Here only the last two hours count, and only space-time
/// proximity: two members are together when their latest sightings are on one report, or close enough that a gang could
/// have made the trip in the time between. Members reported in different places at the same time are different gangs,
/// whatever alliance they share. A member who died is with no one until a later report names them with other members.
/// </summary>
public static class GroupPresence
{
    /// <summary>Evidence older than this says nothing about who someone is with now.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromHours(2);

    /// <summary>A member this close to the gang's system counts as with it, whatever the timing.</summary>
    public const int NearJumps = 3;

    /// <summary>A gang moving on: up to this many jumps per minute over the first minutes...</summary>
    public const double BurstJumpsPerMinute = 0.5;

    /// <summary>...and this many sustained (stops to fight, scout and regroup).</summary>
    public const double SustainedJumpsPerMinute = 0.25;

    /// <summary>However long ago, a sighting further than this from the gang isn't the same gang.</summary>
    public const int MaxReachJumps = 15;

    /// <summary>A pilot on a mail just after their death only landed damage before dying; it isn't them back in a new ship.</summary>
    public static readonly TimeSpan RefitCooldown = FleetRoster.RefitCooldown;

    /// <summary>Jumps a gang could plausibly cover in <paramref name="elapsed"/>, plus the "near" margin.</summary>
    public static int Reach(TimeSpan elapsed)
    {
        var minutes = Math.Abs(elapsed.TotalMinutes);
        var travel = Math.Min(minutes * BurstJumpsPerMinute, 5 + minutes * SustainedJumpsPerMinute);
        return Math.Min(MaxReachJumps, NearJumps + (int)Math.Ceiling(travel));
    }

    /// <summary>Whether two sightings could be the same gang: one report, or close enough for the time between them.</summary>
    public static bool Near(HostileSighting a, HostileSighting b, Func<long, long, int, int?> distance) =>
        a.ReportKey == b.ReportKey || a.SystemId == b.SystemId
        || distance(a.SystemId, b.SystemId, Reach(a.TimestampUtc - b.TimestampUtc)) is not null;

    /// <param name="members">The group's tracked members, each with their recent sightings (any order).</param>
    /// <param name="distance">Jumps between two systems, or null when further than the given limit.</param>
    /// <param name="losses">Known losses per character from outside the tracker (zKill), latest first or any order.</param>
    /// <param name="fleetSharedReports">Reports (intel keys, "km:" killmail keys) that carried another pilot of the member's
    /// fleet (see <see cref="FleetLinker"/>), from every attacker on the mail and not only the few recorded as sightings:
    /// one of these also counts as being seen with the others again.</param>
    public static GroupPresenceResult Evaluate(
        IReadOnlyList<TrackedHostile> members,
        Func<long, long, int, int?> distance,
        DateTime nowUtc,
        IReadOnlyDictionary<long, DateTime>? losses = null,
        IReadOnlySet<string>? fleetSharedReports = null)
    {
        if (members.Count < 2) return GroupPresenceResult.Empty;
        var since = nowUtc - Window;
        var fresh = members
            .Select(m => (Member: m, Own: m.RecentSightings
                .Where(s => s.TimestampUtc >= since && s.TimestampUtc <= nowUtc.AddMinutes(1))
                .OrderBy(s => s.TimestampUtc).ToList()))
            .Where(x => x.Own.Count > 0)
            .ToList();
        // Reports naming 2+ members on the same side (victims weren't flying with them).
        var sharedKeys = fresh.SelectMany(x => x.Own.Where(s => !s.IsVictim).Select(s => (s.ReportKey, x.Member.Name)))
            .GroupBy(x => x.ReportKey)
            .Where(g => g.Select(x => x.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2)
            .Select(g => g.Key)
            .ToHashSet();
        if (fleetSharedReports is not null) sharedKeys.UnionWith(fleetSharedReports);

        var away = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var candidates = new List<(TrackedHostile Member, HostileSighting Latest)>();
        foreach (var (member, own) in fresh)
        {
            var latest = own.LastOrDefault(s => !s.IsVictim);
            var death = own.Where(s => s.IsVictim).Select(s => (DateTime?)s.TimestampUtc).Max();
            if (member.CharacterId is { } cid && losses?.GetValueOrDefault(cid) is { } lost && lost >= since && lost <= nowUtc
                && (death is null || lost > death))
            {
                death = lost;
            }

            if (death is { } died)
            {
                if (latest is null || latest.TimestampUtc <= died + RefitCooldown)
                {
                    away[member.Name] = $"died {Describe(nowUtc - died)} ago";
                    continue;
                }

                // Reshipped: back with the others only once a report names them together again.
                if (!own.Any(s => !s.IsVictim && s.TimestampUtc > died + RefitCooldown && sharedKeys.Contains(s.ReportKey)))
                {
                    away[member.Name] = $"died {Describe(nowUtc - died)} ago, seen alone since";
                    continue;
                }
            }

            if (latest is not null) candidates.Add((member, latest));
        }

        // Gangs around the newest sighting first; whoever is near it in space and time is with that gang.
        var gangs = new List<NowGang>();
        var remaining = candidates.OrderByDescending(c => c.Latest.TimestampUtc).ToList();
        while (remaining.Count > 0)
        {
            var anchor = remaining[0].Latest;
            var with = remaining.Where(c => Near(c.Latest, anchor, distance)).ToList();
            if (with.Count >= 2)
            {
                gangs.Add(new NowGang(anchor, with.Select(c => c.Member).ToList()));
            }
            else
            {
                away[remaining[0].Member.Name] = $"seen alone in {Name(anchor)} {Describe(nowUtc - anchor.TimestampUtc)} ago, away from the others";
            }

            remaining.RemoveAll(c => with.Contains(c));
        }

        return new GroupPresenceResult(gangs, away);
    }

    /// <summary>
    /// A gang's own evidence: its members' sightings in the last <see cref="Window"/> that form one plausible path back from
    /// the anchor (a member's report from somewhere the gang couldn't have been is another gang's), plus older reports
    /// that named 2+ of them together (earlier roams of this same gang).
    /// </summary>
    public static List<HostileSighting> Evidence(NowGang gang, Func<long, long, int, int?> distance, DateTime nowUtc)
    {
        var since = nowUtc - Window;
        var all = gang.Members.SelectMany(m => m.RecentSightings).Where(s => s.TimestampUtc <= nowUtc.AddMinutes(1)).ToList();
        var kept = new List<HostileSighting>();
        var current = gang.Anchor;
        foreach (var s in all.Where(s => s.TimestampUtc >= since).OrderByDescending(s => s.TimestampUtc))
        {
            if (!Near(s, current, distance)) continue;
            kept.Add(s);
            current = s;
        }

        var olderShared = all.Where(s => s.TimestampUtc < since && !s.IsVictim)
            .GroupBy(s => s.ReportKey)
            .Where(g => g.Select(s => s.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() >= 2)
            .Select(g => g.Key)
            .ToHashSet();
        kept.AddRange(all.Where(s => s.TimestampUtc < since && olderShared.Contains(s.ReportKey)));
        return kept.OrderBy(s => s.TimestampUtc).ToList();
    }

    private static string Name(HostileSighting s) => string.IsNullOrWhiteSpace(s.SystemName) ? $"#{s.SystemId}" : s.SystemName;

    public static string Describe(TimeSpan age) => age.TotalMinutes < 1 ? "<1m"
        : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m"
        : $"{(int)age.TotalHours}h{(age.Minutes > 0 ? $" {age.Minutes}m" : "")}";
}
