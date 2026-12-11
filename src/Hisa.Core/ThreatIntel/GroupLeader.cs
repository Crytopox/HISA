using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Why a pilot was picked as a group's leader.</summary>
public enum GroupLeaderBasis
{
    /// <summary>A member on the priority watchlist (the highest-scored one, if several).</summary>
    Watchlist,
    /// <summary>Recently seen in a Monitor or a command ship, the hulls an FC or fleet booster flies.</summary>
    CommandShip,
    /// <summary>No better signal: the member with the highest threat score.</summary>
    ThreatScore,
    /// <summary>No scores yet: the member seen most often.</summary>
    MostSeen
}

public sealed record GroupLeaderPick(TrackedHostile Pilot, GroupLeaderBasis Basis)
{
    public string Describe() => Basis switch
    {
        GroupLeaderBasis.Watchlist => "on your watchlist",
        GroupLeaderBasis.CommandShip => "flying a command hull",
        GroupLeaderBasis.ThreatScore => "highest threat score",
        _ => "seen most often"
    };
}

/// <summary>
/// Best guess at who leads a hostile group. Intel and killmails carry no fleet roles, so this ranks what we can see:
/// a priority-watchlisted member first, then a member recently in a Monitor or command ship, then the top threat score.
/// </summary>
public static class GroupLeader
{
    public static GroupLeaderPick? Choose(IReadOnlyList<TrackedHostile> active, Func<long, int?>? shipGroupOf, DateTime sinceUtc)
    {
        if (active.Count == 0) return null;

        static int Score(TrackedHostile h) => h.Profile?.Score ?? -1;
        static int Seen(TrackedHostile h) => h.RecentSightings.Count;

        var watched = active
            .Where(h => h.Watch is { Mode: ThreatWatchMode.Priority, IsCorporation: false })
            .OrderByDescending(Score).ThenByDescending(Seen)
            .FirstOrDefault();
        if (watched is not null) return new(watched, GroupLeaderBasis.Watchlist);

        if (shipGroupOf is not null)
        {
            int CommandRank(TrackedHostile h) => h.RecentSightings
                .Where(s => !s.IsVictim && s.TimestampUtc >= sinceUtc && s.ShipTypeId is > 0)
                .Select(s => shipGroupOf(s.ShipTypeId!.Value) switch
                {
                    EveShipGroups.FlagCruiser => 2,
                    EveShipGroups.CommandShip => 1,
                    _ => 0
                })
                .DefaultIfEmpty(0)
                .Max();

            var commander = active
                .Select(h => (Pilot: h, Rank: CommandRank(h)))
                .Where(x => x.Rank > 0)
                .OrderByDescending(x => x.Rank).ThenByDescending(x => Score(x.Pilot)).ThenByDescending(x => Seen(x.Pilot))
                .Select(x => x.Pilot)
                .FirstOrDefault();
            if (commander is not null) return new(commander, GroupLeaderBasis.CommandShip);
        }

        var top = active.OrderByDescending(Score).ThenByDescending(Seen).First();
        return new(top, Score(top) >= 0 ? GroupLeaderBasis.ThreatScore : GroupLeaderBasis.MostSeen);
    }
}
