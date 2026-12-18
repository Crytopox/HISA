using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class RoamSessionsTests
{
    private static readonly DateTime Now = new(2026, 12, 7, 20, 0, 0, DateTimeKind.Utc);

    private static RoamEvidence Intel(double minutesAgo, int size, long pilot = 1) =>
        new(Now.AddMinutes(-minutesAgo), 100, RoamEvidenceKind.Intel, size, [pilot]);

    private static RoamEvidence Mail(double minutesAgo, IEnumerable<long> side, long id, params long[] lost) =>
        new(Now.AddMinutes(-minutesAgo), 200, RoamEvidenceKind.Killmail, side.Count(), side.ToList(), id, lost);

    [Fact]
    public void AnHourWithNothing_StartsANewRoam()
    {
        var sessions = RoamSessions.Split([Intel(150, 30), Intel(130, 25), Intel(1, 3)]);

        Assert.Equal(2, sessions.Count);
        Assert.Equal(30, sessions[0].PeakSize);
        Assert.Equal(3, RoamSessions.Current(sessions, Now)!.LatestSize);
        Assert.Same(sessions[0], RoamSessions.Previous(sessions, Now));
    }

    [Fact]
    public void AKillmailWithADifferentSmallGang_StartsANewRoam_EvenWithoutAGap()
    {
        var fleet = Enumerable.Range(1, 30).Select(i => (long)i).ToList();
        var sessions = RoamSessions.Split([Mail(40, fleet, 1), Mail(30, fleet.Take(28), 2, 29, 30), Mail(10, [1, 900, 901, 902], 3)]);

        Assert.Equal(2, sessions.Count);
        Assert.Equal(2, sessions[0].Lost.Count);
        Assert.Equal(4, sessions[1].LatestSize);
        Assert.Empty(sessions[1].Lost);
    }

    [Fact]
    public void AKillmailWithTheSamePilots_ContinuesTheRoam()
    {
        var fleet = Enumerable.Range(1, 30).Select(i => (long)i).ToList();
        var sessions = RoamSessions.Split([Mail(40, fleet, 1), Mail(20, fleet.Take(12), 2)]);

        Assert.Single(sessions);
        Assert.Equal(2, sessions[0].Kills);
    }

    [Fact]
    public void ASmallerZkillKill_StartsANewRoam()
    {
        var sessions = RoamSessions.Split([Intel(40, 20), new RoamEvidence(Now.AddMinutes(-20), 300, RoamEvidenceKind.Zkill, 4, [1])]);

        Assert.Equal(2, sessions.Count);
    }

    [Fact]
    public void Confidence_FadesAndTheRoamEndsAtTwoHours()
    {
        Assert.Equal(1, RoamSessions.Confidence(TimeSpan.FromMinutes(20)));
        Assert.Equal(0.6, RoamSessions.Confidence(TimeSpan.FromMinutes(66)), 3);
        Assert.Equal(0, RoamSessions.Confidence(TimeSpan.FromHours(2)));
        var sessions = RoamSessions.Split([Intel(181, 10)]);
        Assert.Null(RoamSessions.Current(sessions, Now));
        Assert.NotNull(RoamSessions.Previous(sessions, Now));
    }

    [Fact]
    public void PartOfABigFleetOnASmallKill_ContinuesTheRoam()
    {
        var fleet = Enumerable.Range(1, 140).Select(i => (long)i).ToList();
        var sessions = RoamSessions.Split([Mail(40, fleet, 1), Mail(30, fleet.Take(14), 2), Mail(25, fleet.Skip(20).Take(95), 3)]);

        Assert.Single(sessions);
        Assert.Equal(3, sessions[0].Kills);
    }

    [Fact]
    public void ASizeJumpAtAKnownMerge_ContinuesTheRoam()
    {
        var crew = Enumerable.Range(1, 8).Select(i => (long)i).ToList();
        var merged = crew.Concat(Enumerable.Range(100, 40).Select(i => (long)i)).ToList();
        // The crew's next mail has 40 more pilots, few of them known: without the merge it looks like another gang.
        RoamEvidence[] evidence = [Mail(40, crew, 1), Mail(30, merged.Skip(6), 2)];

        Assert.Equal(2, RoamSessions.Split(evidence).Count);
        Assert.Single(RoamSessions.Split(evidence, [Now.AddMinutes(-29)]));
    }
}
