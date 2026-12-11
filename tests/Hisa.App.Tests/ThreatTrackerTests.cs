using Hisa.Core.Models;

namespace Hisa.App.Tests;

public sealed class ThreatTrackerTests
{
    private static TrackedHostile Hostile(string name, int? score, long systemId, int reported = 1, double minutesAgo = 0) => new()
    {
        Name = name,
        CharacterId = name.GetHashCode() & 0x7fffffff,
        ObservedGroupSize = reported,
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
        Assert.Equal("+3", near.GroupText);
        Assert.Equal("Show S1 on the map · 2j", near.JumpTooltip);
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
    public void Row_ShowsTrendArrowAfterABigScoreJump_AndNoKillmailRole()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow;
        vm.Update([Hostile("Pilot", 40, 1)], new Dictionary<long, int>(), now);
        vm.Update([Hostile("Pilot", 44, 1)], new Dictionary<long, int>(), now);
        Assert.Equal(string.Empty, vm.Rows[0].TrendText);

        vm.Update([Hostile("Pilot", 60, 1)], new Dictionary<long, int>(), now);
        Assert.Equal(" ▲", vm.Rows[0].TrendText);
        vm.Rows[0].RefreshAge(now + ThreatTrackerRow.TrendDisplayTime);
        Assert.Equal(string.Empty, vm.Rows[0].TrendText);

        var km = new HostileSighting
        {
            Name = "Closer", SystemId = 1, SystemName = "S1", TimestampUtc = now, Source = HostileSightingSource.Killmail,
            ReportKey = "km:1", ReportedCount = 30, KillmailRole = "final blow"
        };
        vm.Update([new TrackedHostile { Name = "Closer", LastSighting = km, RecentSightings = [km] }], new Dictionary<long, int>(), now);
        var closer = vm.Rows.Single(r => r.Name == "Closer");
        Assert.DoesNotContain(closer.Sightings, s => s.Detail.Contains("final blow", StringComparison.Ordinal));
    }

    [Fact]
    public void Tags_HideGangSizesAndKillboardCapitals_ButShowInCapitalNow()
    {
        var vm = new ThreatTrackerViewModel();
        var hostile = Hostile("Pilot", 50, 1);
        var profile = hostile.Profile! with
        {
            Archetypes = ThreatArchetype.SmallGang | ThreatArchetype.LargeFleet | ThreatArchetype.Capital | ThreatArchetype.Explorer
        };
        vm.Update([new TrackedHostile { Name = hostile.Name, Profile = profile, LastSighting = hostile.LastSighting,
            RecentSightings = hostile.RecentSightings, InCapital = true }], new Dictionary<long, int>(), DateTime.UtcNow);

        Assert.Equal(["In capital", "Explorer"], vm.Rows[0].Tags.Select(t => t.Text));
    }

    [Fact]
    public void Fleets_MixGroupAndSoloUnits_WithTheRoster()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow;
        var a = Hostile("Alpha", 60, 1);
        var b = Hostile("Bravo", 40, 1);
        var solo = Hostile("Lone", 30, 2);
        var roster = new RosterView
        {
            Members =
            [
                new RosterMember(1, "Alpha", now, now, null, 2, null, false, RosterStatus.Active),
                new RosterMember(2, "Bravo", now, now, null, 2, null, false, RosterStatus.Active),
                new RosterMember(3, "Charlie", now, now, null, 1, now.AddMinutes(-4), true, RosterStatus.Lost)
            ],
            LastMailTotal = 3, LastMailKnown = 2, LastMailUtc = now.AddMinutes(-2), KillmailCount = 2
        };
        vm.UpdateGroups(
        [
            new HostileGroupView { Key = 1, UnitKey = "g:1", Name = "Alpha +1", ActiveMembers = [a, b], ActiveSize = 2, MaxScore = 60,
                Level = ThreatLevel.High, LastSighting = a.LastSighting, Roster = roster },
            new HostileGroupView { Key = 9, UnitKey = "p:Lone", IsSolo = true, Name = "Lone", ActiveMembers = [solo], ActiveSize = 1,
                MaxScore = 30, Level = ThreatLevel.Medium, LastSighting = solo.LastSighting }
        ], new Dictionary<long, int>(), now);

        Assert.Equal("Fleets 2", vm.GroupsTabText);
        var group = vm.Groups.Single(g => g.IsGroup);
        Assert.Equal("· 1 lost", group.SizeText);
        Assert.Contains("known 3 · active 2 · lost 1", group.RosterText, StringComparison.Ordinal);
        Assert.Contains("3 = 2 known + 1 new", group.RosterMailText, StringComparison.Ordinal);
        Assert.Equal("Charlie", Assert.Single(group.LostChips).Name);
        var loner = vm.Groups.Single(g => g.IsSolo);
        Assert.Equal("p:Lone", loner.TrailKey);
        Assert.Equal(string.Empty, loner.SizeText);
    }

    [Fact]
    public void Fleets_SplitThisRoamFromAnEarlierOne()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow;
        var a = Hostile("Alpha", 60, 1);
        var b = Hostile("Bravo", 40, 1);
        var old = new HostileSighting
        {
            Name = "Bravo", SystemId = 2, SystemName = "Thera", TimestampUtc = now.AddMinutes(-150),
            Source = HostileSightingSource.Killmail, ReportKey = "k", ReportedCount = 40
        };
        vm.UpdateGroups(
        [
            new HostileGroupView
            {
                Key = 1, UnitKey = "g:1", Name = "Alpha", ActiveMembers = [a, b], SessionMembers = [a], ActiveSize = 3, MaxScore = 60,
                Level = ThreatLevel.High, LastSighting = a.LastSighting, Trail = [old, a.LastSighting], TogetherConfidence = 0.6,
                Session = new Hisa.Core.ThreatIntel.RoamSession { StartUtc = now.AddMinutes(-70), EndUtc = now.AddMinutes(-70) },
                PreviousRoam = new PreviousRoam
                {
                    StartUtc = now.AddMinutes(-180), EndUtc = now.AddMinutes(-120), SystemName = "Thera", PeakSize = 40, Kills = 12, Lost = 1,
                    LostMembers = [new RosterMember(3, "Charlie", now, now, null, 1, now.AddMinutes(-125), false, RosterStatus.Lost)]
                }
            }
        ], new Dictionary<long, int>(), now);

        var group = vm.Groups.Single();
        Assert.Equal("~3?", group.ActiveSizeText);
        Assert.StartsWith("Last seen together 1h", group.SizeTooltip, StringComparison.Ordinal);
        Assert.Equal(["Alpha"], group.SessionChips.Select(c => c.Name));
        Assert.Equal(["Bravo"], group.MemberChips.Select(c => c.Name));
        Assert.Equal("Earlier roam · 2h ago in Thera: ~40 pilots, 12 kills, 1 lost", group.PreviousRoamText);
        Assert.Equal("Show 1 lost", group.PreviousLostButtonText);
        Assert.Equal(string.Empty, group.SizeText);
        Assert.Single(group.Sightings);
        Assert.Equal("Thera", Assert.Single(group.EarlierSightings).SystemName);
    }

    [Fact]
    public void Rows_GetRecencySectionHeadersOnlyOnTheFirstRowOfEachBucket()
    {
        var vm = new ThreatTrackerViewModel();
        vm.Update([Hostile("A", 50, 1), Hostile("B", 40, 1, minutesAgo: 3), Hostile("C", 40, 1, minutesAgo: 30), Hostile("D", 40, 1, minutesAgo: 90)],
            new Dictionary<long, int>(), DateTime.UtcNow);

        Assert.Equal(["NOW", "", "LAST HOUR", "EARLIER"], vm.Rows.Select(r => r.SectionTitle));
        Assert.Equal("Pilots 4", vm.PilotsTabText);
    }

    [Fact]
    public void SplitReasons_SeparatesLiveAndKillboardParts()
    {
        var (now, killboard, header) = ThreatTrackerRow.SplitReasons(
            ["Capability 42", "  +18 Capitals profile", "Right now", "  +8 camping Jita for 30m"]);

        Assert.Equal(["+8 camping Jita for 30m"], now);
        Assert.Equal(["+18 Capitals profile"], killboard);
        Assert.Equal("Killboard · 42", header);
    }

    [Fact]
    public void DescribeSystemThreat_HasTypeGangAndCampButNoNames()
    {
        var now = DateTime.UtcNow;
        var summary = new SystemThreatSummary(68, ThreatLevel.High, ThreatArchetype.HotDropper, "Some Pilot")
        {
            GroupName = "Some Pilot +7", GroupSize = 8,
            Camp = new Hisa.Core.ThreatIntel.CampInfo(1, "Jita", now.AddMinutes(-35), 4)
        };

        var text = MainWindowViewModel.DescribeSystemThreat(summary, now);

        Assert.Equal("Hot dropper · gang ~8 · camping 35m", text);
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

    [Fact]
    public void WatchlistEditor_AddsACorporation_SeparateFromAPilotOfTheSameName()
    {
        var editor = new ThreatWatchlistEditor();
        editor.NewName = "Echo";
        editor.AddNew();
        editor.NewKind = ThreatWatchKind.Corporation;
        Assert.Equal("Corporation name or ticker", editor.NewNameWatermark);
        editor.NewName = "ECHO";
        editor.NewLabel = "droppers";
        editor.AddNew();

        var entries = editor.ToEntries();
        Assert.Equal(2, entries.Count);
        var corp = Assert.Single(entries, e => e.Kind == ThreatWatchKind.Corporation);
        Assert.Equal("droppers", corp.Label);
        Assert.Equal("CORP", editor.Entries.Single(e => e.Kind == ThreatWatchKind.Corporation).KindText);
    }

    [Theory]
    [InlineData(15, "15m")]
    [InlineData(60, "1h")]
    [InlineData(180, "3h")]
    [InlineData(1440, "24h")]
    public void WindowLabels_SwitchToHoursFromAnHour(int minutes, string label) =>
        Assert.Equal(label, ThreatTrackerViewModel.FormatWindow(minutes));
}
