using Hisa.Core.Models;

namespace Hisa.App.Tests;

public sealed class ThreatTrackerTests
{
    private static TrackedHostile Hostile(string name, int? score, long systemId, int reported = 1, double minutesAgo = 0) => new()
    {
        Name = name,
        CharacterId = name.GetHashCode() & 0x7fffffff,
        Profile = score is { } s
            ? new PilotThreatProfile { CharacterId = 1, Name = name, Score = s, Level = Hisa.Core.ThreatIntel.ThreatScoreCalculator.LevelFor(s),
                Archetypes = ThreatArchetype.HotDropper | ThreatArchetype.SmallGang }
            : null,
        LastSighting = new HostileSighting
        {
            Name = name, SystemId = systemId, SystemName = $"S{systemId}", TimestampUtc = DateTime.UtcNow.AddMinutes(-minutesAgo),
            Source = HostileSightingSource.Intel, ReportKey = name, ReportedCount = reported
        },
        RecentSightings =
        [
            new HostileSighting
            {
                Name = name, SystemId = systemId, SystemName = $"S{systemId}", TimestampUtc = DateTime.UtcNow.AddMinutes(-minutesAgo),
                Source = HostileSightingSource.Intel, ReportKey = name, ReportedCount = reported
            }
        ]
    };

    [Fact]
    public void Update_FiltersByScoreAndJumps_AndKeepsRowsStable()
    {
        var vm = new ThreatTrackerViewModel();
        var jumps = new Dictionary<long, int> { [1] = 2, [2] = 9 };
        vm.Update([Hostile("Near", 80, 1, reported: 4), Hostile("Far", 40, 2), Hostile("Unknown", null, 3)], jumps, DateTime.UtcNow);

        Assert.Equal(["Near", "Far", "Unknown"], vm.Rows.Select(r => r.Name));
        var near = vm.Rows[0];
        Assert.Equal("80", near.ScoreText);
        Assert.Equal("2j", near.JumpsText);
        Assert.Equal("+3 with them", near.GroupText);
        Assert.Contains(near.Tags, t => t.Text == "Hot dropper");
        Assert.Equal("…", vm.Rows[2].ScoreText);

        vm.MinimumScore = 50;
        Assert.Equal(["Near"], vm.Rows.Select(r => r.Name));

        vm.MinimumScore = 0;
        vm.MaxJumps = 5;
        Assert.Equal(["Near"], vm.Rows.Select(r => r.Name));
        Assert.Same(near, vm.Rows[0]);
    }

    [Fact]
    public void Update_SortsByLastSeenThenScore()
    {
        var vm = new ThreatTrackerViewModel();
        vm.Update([Hostile("OldHigh", 90, 1, minutesAgo: 30), Hostile("NewLow", 20, 1), Hostile("NewHigh", 60, 1)],
            new Dictionary<long, int>(), DateTime.UtcNow);

        Assert.Equal(["NewHigh", "NewLow", "OldHigh"], vm.Rows.Select(r => r.Name));
    }

    [Fact]
    public void CurrentMapOption_ShowsOnlySystemsInTheOpenMap()
    {
        var vm = new ThreatTrackerViewModel();
        var hostiles = new[] { Hostile("Inside", 50, 1), Hostile("Outside", 50, 2) };

        vm.CurrentMapFilter = id => id == 1;
        vm.MaxJumps = ThreatTrackerViewModel.CurrentMapJumps;
        vm.Update(hostiles, new Dictionary<long, int>(), DateTime.UtcNow);
        Assert.Equal(["Inside"], vm.Rows.Select(r => r.Name));

        // Universe mode passes no filter: everything matches.
        vm.CurrentMapFilter = null;
        vm.Update(hostiles, new Dictionary<long, int>(), DateTime.UtcNow);
        Assert.Equal(2, vm.Rows.Count);
    }

    [Fact]
    public void ExpandTrailAlongGates_NumbersStopsAndFillsGateRoute()
    {
        var now = DateTime.UtcNow;
        HostileSighting At(long system, int minutesAgo) => new()
        {
            Name = "P", SystemId = system, TimestampUtc = now.AddMinutes(-minutesAgo), Source = HostileSightingSource.Intel, ReportKey = $"{system}{minutesAgo}"
        };
        var graph = new Hisa.Core.ThreatIntel.JumpGraph([(1, 2), (2, 3), (3, 4)]);

        var trail = MainWindowViewModel.ExpandTrailAlongGates([At(1, 30), At(1, 25), At(4, 10)], graph);

        Assert.Equal(new long[] { 1, 2, 3, 4 }, trail.Select(p => p.SystemId).ToArray());
        Assert.Equal(new[] { true, false, false, true }, trail.Select(p => p.IsStop).ToArray());
        Assert.Equal(1, trail[0].StopNumber);
        Assert.Equal(2, trail[3].StopNumber);
    }

    [Fact]
    public void BreadthFirstJumps_CountsHopsFromNearestOrigin()
    {
        var adjacency = new Dictionary<long, List<long>>
        {
            [1] = [2], [2] = [1, 3], [3] = [2, 4], [4] = [3, 5], [5] = [4]
        };

        var distances = MainWindowViewModel.BreadthFirstJumps(adjacency, [1, 5], maxDepth: 10);

        Assert.Equal(0, distances[1]);
        Assert.Equal(1, distances[2]);
        Assert.Equal(2, distances[3]);
        Assert.Equal(1, distances[4]);

        var limited = MainWindowViewModel.BreadthFirstJumps(adjacency, [1], maxDepth: 2);
        Assert.False(limited.ContainsKey(4));
    }
}
