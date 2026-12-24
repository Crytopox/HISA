using Avalonia.Headless.XUnit;
using Hisa.Core.Models;

namespace Hisa.App.Tests;

// These run as Avalonia tests because the rows use the shared theme brushes, which belong to the UI thread.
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

    [AvaloniaFact]
    public void Update_FiltersByScoreAndJumps_AndKeepsRowsStable()
    {
        var vm = new ThreatTrackerViewModel();
        var jumps = new Dictionary<long, int> { [1] = 2, [2] = 9 };
        vm.Update([Hostile("Near", 80, 1, reported: 4), Hostile("Far", 40, 2), Hostile("Unknown", null, 3)], jumps, DateTime.UtcNow);

        Assert.Equal(["Near", "Far", "Unknown"], vm.Entries.Select(e => e.Name));
        var near = vm.Entries[0].PilotRow!;
        Assert.Equal("80", near.ScoreText);
        Assert.Equal("2j", near.JumpsText);
        Assert.Equal("+3", near.GroupText);
        Assert.Equal("Show S1 on the map · 2j", near.JumpTooltip);
        Assert.Contains(near.Tags, t => t.Text == "Hot dropper");
        Assert.Equal("…", vm.Entries[2].PilotRow!.ScoreText);

        vm.MinimumScore = 50;
        Assert.Equal(["Near"], vm.Entries.Select(e => e.Name));

        vm.MinimumScore = 0;
        vm.MaxJumps = 5;
        Assert.Equal(["Near"], vm.Entries.Select(e => e.Name));
        Assert.Same(near, vm.Entries[0].PilotRow);
    }

    [AvaloniaFact]
    public void Update_KeepsTheListsOnScreen_UntilTheirContentChanges()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow.AddSeconds(10);
        vm.Update([Hostile("Near", 80, 1)], new Dictionary<long, int>(), now);
        var entry = vm.Entries[0];
        var row = entry.PilotRow!;
        var before = Lists();
        Assert.NotEmpty(row.InlineTags);
        Assert.NotEmpty(row.ProfileFacts);
        Assert.NotEmpty(row.Sightings);

        // The same pilot again, as every refresh sends them: each list is the one already shown.
        vm.Update([Hostile("Near", 80, 1)], new Dictionary<long, int>(), now);
        Assert.Equal(before, Lists(), ReferenceEqualityComparer.Instance);

        // Five minutes on, only the ages differ; the tags stay as they are.
        vm.Update([Hostile("Near", 80, 1)], new Dictionary<long, int>(), now.AddMinutes(5));
        Assert.Same(before[0], row.InlineTags);
        Assert.Equal("5m", Assert.Single(row.Sightings).Age);

        // A new score that adds nothing to the tags leaves them alone; a pilot without a profile has none.
        vm.Update([Hostile("Near", 60, 1)], new Dictionary<long, int>(), now.AddMinutes(5));
        Assert.Same(before[0], row.InlineTags);
        Assert.Equal("60", row.ScoreText);
        vm.Update([Hostile("Near", null, 1)], new Dictionary<long, int>(), now.AddMinutes(5));
        Assert.Empty(row.InlineTags);

        object[] Lists() => [row.InlineTags, row.Tags, row.Sightings, row.ProfileFacts, row.ActivityBars, row.NowReasons,
            row.KillboardReasons, row.Signals, entry.InlineTags, entry.Tags, entry.Sightings, entry.EarlierSightings, entry.KeyPilots];
    }

    [AvaloniaFact]
    public void Update_SortsByLastSeenThenScore()
    {
        var vm = new ThreatTrackerViewModel();
        vm.Update([Hostile("OldHigh", 90, 1, minutesAgo: 30), Hostile("NewLow", 20, 1), Hostile("NewHigh", 60, 1)],
            new Dictionary<long, int>(), DateTime.UtcNow);

        Assert.Equal(["NewHigh", "NewLow", "OldHigh"], vm.Entries.Select(e => e.Name));
    }

    [AvaloniaFact]
    public void CurrentMapOption_ShowsOnlySystemsInTheOpenMap()
    {
        var vm = new ThreatTrackerViewModel();
        var hostiles = new[] { Hostile("Inside", 50, 1), Hostile("Outside", 50, 2) };

        vm.CurrentMapFilter = id => id == 1;
        vm.MaxJumps = ThreatTrackerViewModel.CurrentMapJumps;
        vm.Update(hostiles, new Dictionary<long, int>(), DateTime.UtcNow);
        Assert.Equal(["Inside"], vm.Entries.Select(e => e.Name));

        // Universe mode passes no filter: everything matches.
        vm.CurrentMapFilter = null;
        vm.Update(hostiles, new Dictionary<long, int>(), DateTime.UtcNow);
        Assert.Equal(2, vm.Entries.Count);
    }

    [AvaloniaFact]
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

    [AvaloniaFact]
    public void Row_ShowsTrendArrowAfterABigScoreJump_AndNoKillmailRole()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow;
        vm.Update([Hostile("Pilot", 40, 1)], new Dictionary<long, int>(), now);
        vm.Update([Hostile("Pilot", 44, 1)], new Dictionary<long, int>(), now);
        Assert.Equal(string.Empty, vm.Entries[0].PilotRow!.TrendText);

        vm.Update([Hostile("Pilot", 60, 1)], new Dictionary<long, int>(), now);
        Assert.Equal(" ▲", vm.Entries[0].PilotRow!.TrendText);
        vm.Entries[0].PilotRow!.RefreshAge(now + ThreatTrackerRow.TrendDisplayTime);
        Assert.Equal(string.Empty, vm.Entries[0].PilotRow!.TrendText);

        var km = new HostileSighting
        {
            Name = "Closer", SystemId = 1, SystemName = "S1", TimestampUtc = now, Source = HostileSightingSource.Killmail,
            ReportKey = "km:1", ReportedCount = 30, KillmailRole = "final blow"
        };
        vm.Update([new TrackedHostile { Name = "Closer", LastSighting = km, RecentSightings = [km] }], new Dictionary<long, int>(), now);
        var closer = vm.Entries.Single(e => e.Name == "Closer").PilotRow!;
        Assert.DoesNotContain(closer.Sightings, s => s.Detail.Contains("final blow", StringComparison.Ordinal));
    }

    [AvaloniaFact]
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

        Assert.Equal(["In capital", "Explorer"], vm.Entries[0].PilotRow!.Tags.Select(t => t.Text));
    }

    [AvaloniaFact]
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
        vm.Update([a, b, solo],
        [
            new HostileGroupView { Key = 1, UnitKey = "g:1", Name = "Alpha +1", ActiveMembers = [a, b], ActiveSize = 2, MaxScore = 60,
                Level = ThreatLevel.High, LastSighting = a.LastSighting, Roster = roster },
            new HostileGroupView { Key = 9, UnitKey = "p:Lone", IsSolo = true, Name = "Lone", ActiveMembers = [solo], ActiveSize = 1,
                MaxScore = 30, Level = ThreatLevel.Medium, LastSighting = solo.LastSighting }
        ], new Dictionary<long, int>(), now);

        Assert.Equal("Threats 2 (1 fleet, 1 solo)", vm.Summary);
        var group = vm.Entries.Single(g => g.IsGroup);
        Assert.Equal("· 1 lost", group.SizeText);
        Assert.Contains("known 3 · active 2 · lost 1", group.RosterText, StringComparison.Ordinal);
        Assert.Contains("3 = 2 known + 1 new", group.RosterMailText, StringComparison.Ordinal);
        var loner = vm.Entries.Single(g => g.IsSolo);
        Assert.Same(loner.PilotRow, vm.PilotRow("Lone"));
        Assert.Equal("p:Lone", loner.TrailKey);
        Assert.Equal(string.Empty, loner.SizeText);
    }

    [AvaloniaFact]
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
        vm.Update([a, b],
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

        var group = vm.Entries.Single();
        Assert.Equal("~3?", group.ActiveSizeText);
        Assert.StartsWith("Last seen together 1h", group.SizeTooltip, StringComparison.Ordinal);
        Assert.Equal("Earlier roam · 2h ago in Thera: ~40 pilots, 12 kills, 1 lost", group.PreviousRoamText);
        Assert.Equal(string.Empty, group.SizeText);
        Assert.Single(group.Sightings);
        Assert.Equal("Thera", Assert.Single(group.EarlierSightings).SystemName);
    }

    [AvaloniaFact]
    public void Entries_GetRecencySectionHeadersOnlyOnTheFirstOfEachBucket()
    {
        var vm = new ThreatTrackerViewModel();
        vm.Update([Hostile("A", 50, 1), Hostile("B", 40, 1, minutesAgo: 3), Hostile("C", 40, 1, minutesAgo: 30), Hostile("D", 40, 1, minutesAgo: 90)],
            new Dictionary<long, int>(), DateTime.UtcNow);

        Assert.Equal(["NOW", "", "LAST HOUR", "EARLIER"], vm.Entries.Select(e => e.SectionTitle));
        Assert.Equal("Threats 4 (0 fleets, 4 solo)", vm.Summary);
    }

    private static HostileGroupView Fleet(string key, params TrackedHostile[] members) => new()
    {
        Key = 1, UnitKey = key, Name = $"{members[0].Name} +{members.Length - 1}", ActiveMembers = members, ActiveSize = members.Length,
        MaxScore = members.Max(m => m.Profile?.Score ?? 0), Level = ThreatLevel.High, LastSighting = members[0].LastSighting
    };

    private static HostileGroupView Solo(TrackedHostile pilot) => new()
    {
        Key = 2, UnitKey = $"p:{pilot.Name}", IsSolo = true, Name = pilot.Name, ActiveMembers = [pilot], ActiveSize = 1,
        MaxScore = pilot.Profile?.Score ?? 0, Level = ThreatLevel.Medium, LastSighting = pilot.LastSighting
    };

    [AvaloniaFact]
    public void APilotJoiningAFleet_LeavesTheList_AndTheFleetOpensWithThemInIt()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow;
        var (a, b, scout) = (Hostile("Alpha", 60, 1), Hostile("Bravo", 40, 1), Hostile("Scout", 30, 2));
        vm.Update([a, b, scout], [Fleet("f:1", a, b), Solo(scout)], new Dictionary<long, int>(), now);
        var scoutRow = vm.Entries.Single(e => e.IsSolo).PilotRow!;
        scoutRow.IsExpanded = true;
        vm.TrailFocusKey = "p:Scout";

        vm.Update([a, b, scout], [Fleet("f:1", a, b, scout)], new Dictionary<long, int>(), now);

        var fleet = Assert.Single(vm.Entries);
        Assert.True(fleet.IsExpanded);
        Assert.Contains(scoutRow, fleet.KeyPilots);
        Assert.Equal("Threats 1 (1 fleet, 0 solo)", vm.Summary);
        Assert.Equal("p:Scout", vm.TrailFocusKey);

        // The fleet breaks up: its trail follows the pilots, and the open pilot is open on their own again.
        vm.TrailFocusKey = "f:1";
        vm.Update([a, b, scout], [Fleet("g:9", a, b), Solo(scout)], new Dictionary<long, int>(), now);
        Assert.Equal("g:9", vm.TrailFocusKey);
        Assert.True(vm.Entries.Single(e => e.IsSolo).PilotRow!.IsExpanded);
    }

    [AvaloniaFact]
    public void ADetachedScout_IsListedRightUnderItsFleet_WithWhatItIsDoing()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow;
        var (a, b, scout, other) = (Hostile("Alpha", 60, 1), Hostile("Bravo", 40, 1), Hostile("Scout", 30, 3), Hostile("Other", 70, 5, minutesAgo: 1));
        var scoutUnit = Solo(scout);
        scoutUnit.ParentKey = "f:1";
        scoutUnit.Detachment = new Hisa.Core.ThreatIntel.Detachment(Hisa.Core.ThreatIntel.DetachRole.Scout, 3, "S3", 2, 0.8,
            [Hisa.Core.ThreatIntel.FleetDetachment.AheadReason]);

        vm.Update([a, b, scout, other], [scoutUnit, Solo(other), Fleet("f:1", a, b)], new Dictionary<long, int>(), now);

        Assert.Equal(["Alpha +1", "Scout", "Other"], vm.Entries.Select(e => e.Name));
        var entry = vm.Entries[1];
        Assert.True(entry.IsDetached);
        Assert.Equal(14, entry.IndentMargin.Left);
        Assert.Equal($"↳ Scout for Alpha +1, 2j ahead ({0.80:P0})", entry.DetachText);
        Assert.Equal("Threats 3 (1 fleet, 1 solo, 1 detached)", vm.Summary);

        // Its fleet filtered out: it stands on its own.
        vm.MinimumScore = 65;
        Assert.Equal(["Other"], vm.Entries.Select(e => e.Name));
    }

    [AvaloniaFact]
    public void AFleet_ShowsItsNumbersAndComposition_AndOnlyItsKeyPilotsByName()
    {
        var vm = new ThreatTrackerViewModel();
        var now = DateTime.UtcNow;
        var members = Enumerable.Range(0, 12).Select(i => Hostile($"P{i}", 20 + i, 1)).ToList();
        var fc = members[3];
        var watched = new TrackedHostile
        {
            Name = "Watched", CharacterId = 77, LastSighting = members[0].LastSighting, RecentSightings = members[0].RecentSightings,
            Watch = new ThreatWatchEntry { Name = "Watched", Label = "dropper" }
        };
        members.Add(watched);
        var fleet = new HostileGroupView
        {
            Key = 1, UnitKey = "f:1", Name = "P3 +12", ActiveMembers = members, ActiveSize = 40, EstimatedSize = 45, MaxScore = 31,
            Level = ThreatLevel.Medium, LastSighting = fc.LastSighting, SizeRange = new SizeRange(30, 45),
            HullClasses = [("Destroyers", 30), ("Logistics", 5)], Doctrine = [(49710, 30), (11978, 5)],
            Leader = new Hisa.Core.ThreatIntel.GroupLeaderPick(fc, Hisa.Core.ThreatIntel.GroupLeaderBasis.FcHistory)
            {
                Likelihood = 0.56, Reasons = ["flies Monitors / command ships (55% of kills)"]
            }
        };
        vm.ShipNameResolver = id => id == 49710 ? "Kikimora" : "Scimitar";

        vm.Update(members, [fleet], new Dictionary<long, int>(), now);
        var entry = Assert.Single(vm.Entries);
        entry.IsExpanded = true;

        Assert.Equal("~40 now (30-45) · 13 tracked · up to 45 seen", entry.SizeLineText);
        Assert.Equal("Destroyers 30 · Logistics 5", entry.CompositionText);
        Assert.Equal("Kikimora ×30, Scimitar ×5", entry.ShipText);
        Assert.StartsWith($"FC: P3 ({0.56:P0})", entry.LeaderText, StringComparison.Ordinal);
        Assert.Equal(["P3", "Watched"], entry.KeyPilots.Select(p => p.Name));
        Assert.Equal(["FC", "★ dropper"], entry.KeyPilots.Select(p => p.RoleText));
        Assert.Equal("+11 more tracked pilots", entry.MorePilotsText);
    }

    [AvaloniaFact]
    public void SplitReasons_SeparatesLiveAndKillboardParts()
    {
        var (now, killboard, header) = ThreatTrackerRow.SplitReasons(
            ["Capability 42", "  +18 Capitals profile", "Right now", "  +8 camping Jita for 30m"]);

        Assert.Equal(["+8 camping Jita for 30m"], now);
        Assert.Equal(["+18 Capitals profile"], killboard);
        Assert.Equal("Killboard · 42", header);
    }

    [AvaloniaFact]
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

    [AvaloniaFact]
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

    [AvaloniaFact]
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

    [AvaloniaTheory]
    [InlineData(15, "15m")]
    [InlineData(60, "1h")]
    [InlineData(180, "3h")]
    [InlineData(1440, "24h")]
    public void WindowLabels_SwitchToHoursFromAnHour(int minutes, string label) =>
        Assert.Equal(label, ThreatTrackerViewModel.FormatWindow(minutes));
}
