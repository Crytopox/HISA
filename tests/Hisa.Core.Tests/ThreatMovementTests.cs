using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class JumpGraphTests
{
    // 1 - 2 - 3 - 4, plus 2 - 5
    private static readonly JumpGraph Graph = new([(1, 2), (2, 3), (3, 4), (2, 5)]);

    [Fact]
    public void Distance_CountsHopsBothWaysAndHandlesUnknownSystems()
    {
        Assert.Equal(0, Graph.Distance(3, 3));
        Assert.Equal(3, Graph.Distance(1, 4));
        Assert.Equal(3, Graph.Distance(4, 1));
        Assert.Equal(3, Graph.Distance(5, 4));
        Assert.Null(Graph.Distance(1, 99));
        Assert.Null(Graph.Distance(1, 4, maxDepth: 2));
    }

    [Fact]
    public void Path_FollowsGatesAndIncludesBothEnds()
    {
        Assert.Equal(new long[] { 5, 2, 3, 4 }, Graph.Path(5, 4));
        Assert.Equal(new long[] { 3 }, Graph.Path(3, 3));
        Assert.Null(Graph.Path(1, 99));
        Assert.Null(Graph.Path(1, 4, maxDepth: 2));
    }

    [Fact]
    public void WithinRadius_ReturnsDistances()
    {
        var within = Graph.WithinRadius(2, 1);
        Assert.Equal(new Dictionary<long, int> { [2] = 0, [1] = 1, [3] = 1, [5] = 1 }, within);
    }
}

public sealed class MovementAnalysisTests
{
    private static readonly DateTime T0 = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
    private static readonly JumpGraph Line = new(Enumerable.Range(1, 20).Select(i => ((long)i, (long)i + 1)));

    private static HostileSighting At(long system, double minutes) => new()
    {
        Name = "A", SystemId = system, SystemName = $"S{system}", TimestampUtc = T0.AddMinutes(minutes),
        Source = HostileSightingSource.Intel, ReportKey = $"{system}-{minutes}"
    };

    [Fact]
    public void DetectCamp_RequiresThreeReportsOverTwentyMinutesInOneSystem()
    {
        var now = T0.AddMinutes(30);
        var camp = MovementAnalysis.DetectCamp([At(2, 0), At(5, 2), At(5, 10), At(5, 27)], now);

        Assert.NotNull(camp);
        Assert.Equal(5, camp.SystemId);
        Assert.Equal(3, camp.Reports);
        Assert.Equal("camping S5 for 28m", camp.Describe(now));
    }

    [Fact]
    public void DetectCamp_IgnoresPassingThroughStaleAndTooFewReports()
    {
        Assert.Null(MovementAnalysis.DetectCamp([At(5, 0), At(6, 10), At(5, 25)], T0.AddMinutes(26)));   // left in between
        Assert.Null(MovementAnalysis.DetectCamp([At(5, 0), At(5, 10), At(5, 25)], T0.AddMinutes(60)));   // last report 35m old
        Assert.Null(MovementAnalysis.DetectCamp([At(5, 0), At(5, 25)], T0.AddMinutes(26)));              // only 2 reports
        Assert.Null(MovementAnalysis.DetectCamp([At(5, 0), At(5, 5), At(5, 10)], T0.AddMinutes(11)));   // under 20 minutes
    }

    [Fact]
    public void Summarize_BuildsLegsAndMedianPace_IgnoringReportGaps()
    {
        // 1 → 3 (2j in 4m) → 3 again → 6 (3j in 6m) → 16 (10j in 3h: a gap, not travel pace)
        var summary = MovementAnalysis.Summarize([At(1, 0), At(3, 4), At(3, 5), At(6, 11), At(16, 191)], Line);

        Assert.Equal(3, summary.Legs.Count);
        Assert.Equal(2, summary.Legs[0].Jumps);
        Assert.Equal(TimeSpan.FromMinutes(6), summary.Legs[1].Elapsed);
        Assert.Equal(2.0, summary.TypicalMinutesPerJump);
        Assert.Equal(16, summary.LastSystemId);
        Assert.Contains("S6 → S16", summary.Describe());
    }

    [Fact]
    public void Summarize_FlagsSystemsSeenOnSeveralDaysAsFrequent()
    {
        var summary = MovementAnalysis.Summarize([At(5, 0), At(5, 60 * 24), At(5, 60 * 48), At(7, 60 * 24 + 5)], Line);
        var top = Assert.Single(summary.FrequentSystems);
        Assert.Equal((5L, 3), (top.SystemId, top.Days));
    }
}

public sealed class GroupInferenceTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    private static GroupMember P(long id) => new(id, $"P{id}", 1000, 99);

    [Fact]
    public void SharedKillmail_LinksPilots_ButOneOldIntelLineDoesNot()
    {
        var pilots = new[] { P(1), P(2), P(3), P(4), P(5) };
        var co = new List<HostileCoSighting>
        {
            new(1, 2, Now.AddMinutes(-10), HostileSightingSource.Killmail),
            new(2, 3, Now.AddMinutes(-10), HostileSightingSource.Killmail),
            new(4, 5, Now.AddDays(-6), HostileSightingSource.Intel)
        };

        var group = Assert.Single(GroupInference.Infer(pilots, co, Now));
        Assert.Equal(1, group.Key);
        Assert.Equal(new long[] { 1, 2, 3 }, group.Members.Select(m => m.CharacterId).Order().ToArray());
    }

    [Fact]
    public void RepeatedIntelLines_LinkPilots()
    {
        var co = new List<HostileCoSighting>
        {
            new(1, 2, Now.AddMinutes(-30), HostileSightingSource.Intel),
            new(1, 2, Now.AddMinutes(-90), HostileSightingSource.Intel)
        };

        Assert.Single(GroupInference.Infer([P(1), P(2)], co, Now));
        Assert.Empty(GroupInference.Infer([P(1), P(2)], co.Take(1), Now));
    }
}
