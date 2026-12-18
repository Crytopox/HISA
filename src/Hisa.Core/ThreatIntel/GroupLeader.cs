using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Why a pilot was picked as a group's leader (their strongest signal).</summary>
public enum GroupLeaderBasis
{
    /// <summary>A member on the priority watchlist.</summary>
    Watchlist,
    /// <summary>In a command ship this roam: fleet boosters, often the FC of a small gang.</summary>
    CommandShip,
    /// <summary>No FC signal: the member with the highest threat score.</summary>
    ThreatScore,
    /// <summary>No scores yet: the member seen most often.</summary>
    MostSeen,
    /// <summary>In a Monitor this roam: only fleet commanders fly it.</summary>
    Monitor,
    /// <summary>Their killboard shows them flying Monitors and command ships.</summary>
    FcHistory
}

public sealed record GroupLeaderPick(TrackedHostile Pilot, GroupLeaderBasis Basis)
{
    /// <summary>How likely they are the fleet's main FC (0-1): 1 for a Monitor pilot.</summary>
    public double Likelihood { get; init; }
    /// <summary>What points to them, strongest first.</summary>
    public IReadOnlyList<string> Reasons { get; init; } = [];

    public string Describe() => Basis switch
    {
        GroupLeaderBasis.Monitor => "flying a Monitor",
        GroupLeaderBasis.Watchlist => "on your watchlist",
        GroupLeaderBasis.CommandShip => "flying a command hull",
        GroupLeaderBasis.FcHistory => "flies Monitors / command ships",
        GroupLeaderBasis.ThreatScore => "highest threat score",
        _ => "seen most often"
    };
}

/// <summary>A pilot who may lead a fleet, with what they flew and did this roam.</summary>
/// <param name="HullsThisRoam">Ship types they were seen in this roam (intel, killmails).</param>
/// <param name="MailsThisRoam">The fleet's killmails they were on this roam.</param>
public sealed record FcCandidate(TrackedHostile Pilot, IReadOnlyCollection<int> HullsThisRoam, int MailsThisRoam = 0);

/// <summary>
/// Best guess at who leads a hostile fleet. Intel and killmails carry no fleet roles, so this weighs what can be seen:
/// a Monitor this roam settles it (only FCs fly one); otherwise a command ship now, a killboard history of Monitors and
/// command ships, the watchlist, big-fleet habits, experience and staying on the fleet's mails add up to a likelihood, with
/// the threat score breaking near-ties. The guess is always available, so the fleet is never held back waiting for one;
/// as data arrives it improves, and <see cref="SwitchMargin"/> keeps the name from flipping between near-equal picks.
/// </summary>
public static class GroupLeader
{
    /// <summary>A new pick replaces the previous one only when this much more likely (or in a Monitor).</summary>
    public const double SwitchMargin = 0.15;

    public static GroupLeaderPick? Choose(IReadOnlyList<TrackedHostile> active, Func<long, int?>? shipGroupOf, DateTime sinceUtc) =>
        Choose(active.Select(h => FromSightings(h, sinceUtc)).ToList(), shipGroupOf, previousLeaderId: null);

    /// <summary>The candidate as seen from their own sightings since <paramref name="sinceUtc"/>.</summary>
    public static FcCandidate FromSightings(TrackedHostile pilot, DateTime sinceUtc, IEnumerable<int>? moreHulls = null, int mails = 0) =>
        new(pilot, pilot.RecentSightings
            .Where(s => !s.IsVictim && s.TimestampUtc >= sinceUtc && s.ShipTypeId is > 0)
            .Select(s => s.ShipTypeId!.Value)
            .Concat(moreHulls ?? [])
            .ToHashSet(), mails);

    /// <param name="previousLeaderId">Last pass's pick: kept unless the new one is clearly better.</param>
    public static GroupLeaderPick? Choose(IReadOnlyList<FcCandidate> candidates, Func<long, int?>? shipGroupOf, long? previousLeaderId)
    {
        if (candidates.Count == 0) return null;
        var fleetMails = Math.Max(1, candidates.Max(c => c.MailsThisRoam));
        var rated = candidates
            .Select(c => (Candidate: c, Rating: Rate(c, shipGroupOf, fleetMails)))
            .OrderByDescending(x => x.Rating.Likelihood)
            .ThenByDescending(x => x.Candidate.Pilot.Profile?.Score ?? -1)
            .ThenByDescending(x => x.Candidate.Pilot.RecentSightings.Count)
            .ThenBy(x => x.Candidate.Pilot.CharacterId ?? long.MaxValue)
            .ToList();
        var best = rated[0];
        if (previousLeaderId is { } prevId && best.Candidate.Pilot.CharacterId != prevId
            && rated.FirstOrDefault(x => x.Candidate.Pilot.CharacterId == prevId) is { Candidate: not null } prev
            && !(best.Rating.Basis == GroupLeaderBasis.Monitor && prev.Rating.Basis != GroupLeaderBasis.Monitor)
            && best.Rating.Likelihood < prev.Rating.Likelihood + SwitchMargin)
        {
            best = prev;
        }

        return new GroupLeaderPick(best.Candidate.Pilot, best.Rating.Basis)
        {
            Likelihood = Math.Round(best.Rating.Likelihood, 2),
            Reasons = best.Rating.Reasons
        };
    }

    /// <summary>How likely this candidate is the main FC, their strongest signal, and why.</summary>
    public static (double Likelihood, GroupLeaderBasis Basis, IReadOnlyList<string> Reasons) Rate(
        FcCandidate candidate, Func<long, int?>? shipGroupOf, int fleetMails = 1)
    {
        var groups = shipGroupOf is null ? [] : candidate.HullsThisRoam.Select(t => shipGroupOf(t)).ToHashSet();
        if (groups.Contains(EveShipGroups.FlagCruiser)) return (1.0, GroupLeaderBasis.Monitor, ["seen in a Monitor this roam"]);

        var parts = new List<(double Weight, GroupLeaderBasis Basis, string Reason)>();
        var pilot = candidate.Pilot;
        var profile = pilot.Profile;
        if (groups.Contains(EveShipGroups.CommandShip)) parts.Add((0.35, GroupLeaderBasis.CommandShip, "in a command ship this roam"));

        if (profile is { TopShips.Count: > 0 } && shipGroupOf is not null)
        {
            var total = profile.TopShips.Sum(s => Math.Max(0, s.Kills));
            var fc = profile.TopShips.Sum(s => shipGroupOf(s.Id) switch
            {
                EveShipGroups.FlagCruiser => s.Kills,
                EveShipGroups.CommandShip => s.Kills * 0.5,
                _ => 0.0
            });
            if (total > 0 && fc > 0)
                parts.Add((0.30 * Math.Min(1, fc / total * 4), GroupLeaderBasis.FcHistory, $"flies Monitors / command ships ({fc / total:P0} of kills)"));
        }

        if (pilot.Watch is { Mode: ThreatWatchMode.Priority, IsCorporation: false })
            parts.Add((0.20, GroupLeaderBasis.Watchlist, "on your watchlist"));
        if (profile?.MedianGangSize is >= 10 and var gang)
            parts.Add((0.10 * Math.Min(1, gang / 30), GroupLeaderBasis.ThreatScore, $"usually in fleets of {gang:0}"));
        if (profile is { ShipsDestroyed: > 0 })
            parts.Add((0.10 * Math.Min(1, profile.ShipsDestroyed / 3000.0), GroupLeaderBasis.ThreatScore, $"{profile.ShipsDestroyed} career kills"));
        if (candidate.MailsThisRoam > 0)
            parts.Add((0.05 * Math.Min(1, (double)candidate.MailsThisRoam / fleetMails), GroupLeaderBasis.ThreatScore,
                $"on {candidate.MailsThisRoam} of the fleet's mails"));
        if (profile is not null) parts.Add((0.05 * Math.Clamp(profile.Score, 0, 100) / 100, GroupLeaderBasis.ThreatScore, $"threat score {profile.Score}"));

        var likelihood = Math.Min(0.95, parts.Sum(p => p.Weight));
        var strongest = parts.Where(p => p.Basis != GroupLeaderBasis.ThreatScore).OrderByDescending(p => p.Weight).FirstOrDefault();
        var basis = strongest.Reason is not null ? strongest.Basis : profile is not null ? GroupLeaderBasis.ThreatScore : GroupLeaderBasis.MostSeen;
        return (likelihood, basis, parts.OrderByDescending(p => p.Weight).Select(p => p.Reason).ToList());
    }
}
