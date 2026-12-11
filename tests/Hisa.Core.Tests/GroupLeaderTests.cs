using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class GroupLeaderTests
{
    private static readonly DateTime Now = new(2026, 12, 10, 20, 0, 0, DateTimeKind.Utc);
    private const int MonitorTypeId = 45534;
    private const int CommandShipTypeId = 22442;
    private const int FrigateTypeId = 587;

    private static readonly Func<long, int?> GroupOf = typeId => typeId switch
    {
        MonitorTypeId => EveShipGroups.FlagCruiser,
        CommandShipTypeId => EveShipGroups.CommandShip,
        FrigateTypeId => EveShipGroups.Frigate,
        _ => null
    };

    private static TrackedHostile Pilot(long id, int? score, int? ship = FrigateTypeId, bool watched = false, int sightings = 1)
    {
        var seen = Enumerable.Range(0, sightings).Select(i => new HostileSighting
        {
            CharacterId = id, Name = $"Pilot {id}", SystemId = 1, TimestampUtc = Now.AddMinutes(-5 - i),
            Source = HostileSightingSource.Killmail, ReportKey = $"km{id}-{i}", ShipTypeId = ship
        }).ToList();
        return new TrackedHostile
        {
            Name = $"Pilot {id}",
            CharacterId = id,
            Profile = score is null ? null : new PilotThreatProfile { CharacterId = id, Score = score.Value },
            LastSighting = seen[0],
            RecentSightings = seen,
            Watch = watched ? new ThreatWatchEntry { Name = $"Pilot {id}", CharacterId = id, Mode = ThreatWatchMode.Priority } : null
        };
    }

    private static GroupLeaderPick Choose(params TrackedHostile[] active) =>
        GroupLeader.Choose(active, GroupOf, Now.AddHours(-2))!;

    [Fact]
    public void AWatchlistedMember_LeadsEvenWithALowerScore()
    {
        var pick = Choose(Pilot(1, 90), Pilot(2, 40, watched: true), Pilot(3, 70, MonitorTypeId));

        Assert.Equal(2, pick.Pilot.CharacterId);
        Assert.Equal(GroupLeaderBasis.Watchlist, pick.Basis);
    }

    [Fact]
    public void AMonitorPilot_BeatsACommandShipAndAHigherScore()
    {
        var pick = Choose(Pilot(1, 95), Pilot(2, 60, CommandShipTypeId), Pilot(3, 30, MonitorTypeId));

        Assert.Equal(3, pick.Pilot.CharacterId);
        Assert.Equal(GroupLeaderBasis.CommandShip, pick.Basis);
    }

    [Fact]
    public void WithNoCommandSignal_TheHighestScoreLeads()
    {
        var pick = Choose(Pilot(1, 50), Pilot(2, 80), Pilot(3, 20));

        Assert.Equal(2, pick.Pilot.CharacterId);
        Assert.Equal(GroupLeaderBasis.ThreatScore, pick.Basis);
    }

    [Fact]
    public void WithNoScoresYet_TheMostSeenMemberLeads()
    {
        var pick = Choose(Pilot(1, null), Pilot(2, null, sightings: 4), Pilot(3, null, sightings: 2));

        Assert.Equal(2, pick.Pilot.CharacterId);
        Assert.Equal(GroupLeaderBasis.MostSeen, pick.Basis);
    }

    [Fact]
    public void ACommandShipSeenBeforeTheRoam_DoesNotCount()
    {
        var old = Pilot(1, 30, CommandShipTypeId);
        var pick = GroupLeader.Choose([old, Pilot(2, 60)], GroupOf, Now)!;

        Assert.Equal(2, pick.Pilot.CharacterId);
        Assert.Equal(GroupLeaderBasis.ThreatScore, pick.Basis);
    }
}
