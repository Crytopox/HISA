using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class EntryAlertGateTests
{
    private static readonly DateTime T0 = new(2026, 12, 13, 20, 0, 0, DateTimeKind.Utc);

    private static TrackedHostile Pilot(string name, int score, string report, DateTime at, ThreatWatchEntry? watch = null, int reported = 1) => new()
    {
        Name = name,
        CharacterId = Math.Abs(name.GetHashCode()),
        Watch = watch,
        Profile = new PilotThreatProfile { CharacterId = 1, Name = name, Score = score, Level = ThreatScoreCalculator.LevelFor(score) },
        LastSighting = new HostileSighting
        {
            Name = name, SystemId = 1, SystemName = "S1", TimestampUtc = at, Source = HostileSightingSource.Intel, ReportKey = report,
            ReportedCount = reported
        }
    };

    private static HostileGroupView Fleet(string key, IReadOnlyList<TrackedHostile> members, int? size = null) => new()
    {
        Key = 1, UnitKey = key, Name = $"{members[0].Name} +{members.Count - 1}", ActiveMembers = members, ActiveSize = size ?? members.Count,
        MaxScore = members.Max(m => m.Profile!.Score), Level = members.Max(m => m.Profile!.Level), LastSighting = members[0].LastSighting
    };

    private static Func<string, HostileGroupView?> In(params HostileGroupView[] units) =>
        name => units.FirstOrDefault(u => u.ActiveMembers.Any(m => m.Name == name));

    private static int NoRank(ThreatWatchEntry _) => 0;

    [Fact]
    public void AFleetSightedInOneReport_AlertsOnce_AndAgainOnlyWhenItGrowsALot()
    {
        var gate = new EntryAlertGate();
        var members = Enumerable.Range(0, 8).Select(i => Pilot($"P{i}", 40 + i, "r1", T0)).ToList();

        // Not grouped yet: one report, one alert.
        var first = gate.Decide(members, _ => null, NoRank, T0);
        Assert.Equal(EntryAlertReason.New, Assert.Single(first).Reason);
        Assert.Equal(8, first[0].Size);

        // Grouped into a fleet a minute later, seen again: same threat, no new alert.
        var fleet = Fleet("f:1", members);
        var again = members.Select(m => Pilot(m.Name, m.Profile!.Score, "r2", T0.AddMinutes(1))).ToList();
        Assert.Empty(gate.Decide(again, In(fleet), NoRank, T0.AddMinutes(1)));

        // A little bigger: no alert. Much bigger, after the throttle: one alert, about the growth.
        var bigger = Fleet("f:1", members, size: 10);
        Assert.Empty(gate.Decide(again, In(bigger), NoRank, T0.AddMinutes(6)));
        var huge = Fleet("f:1", members, size: 20);
        Assert.Empty(gate.Decide(again, In(huge), NoRank, T0.AddMinutes(3)));
        var grew = Assert.Single(gate.Decide(again, In(huge), NoRank, T0.AddMinutes(7)));
        Assert.Equal(EntryAlertReason.Grew, grew.Reason);
        Assert.Equal(2, grew.Sequence);
    }

    [Fact]
    public void SeveralWatchlistedMembers_RaiseOneAlert_ForTheMostImportant()
    {
        var gate = new EntryAlertGate();
        var corp = new ThreatWatchEntry { Name = "Droppers", Kind = ThreatWatchKind.Corporation };
        var fcWatch = new ThreatWatchEntry { Name = "Fc", Label = "FC" };
        var scoutWatch = new ThreatWatchEntry { Name = "Scouty", Label = "scout" };
        var members = new List<TrackedHostile>
        {
            Pilot("CorpGuy", 90, "r1", T0, corp),
            Pilot("Scouty", 20, "r1", T0, scoutWatch),
            Pilot("Fc", 50, "r1", T0, fcWatch),
            Pilot("Line", 30, "r1", T0)
        };
        int Rank(ThreatWatchEntry e) => e.Name switch { "Fc" => 0, "Scouty" => 1, _ => 2 };

        var alert = Assert.Single(gate.Decide(members, In(Fleet("f:1", members)), Rank, T0));

        Assert.Equal("Fc", alert.Pilot.Name);
        Assert.Same(fcWatch, alert.Watch);
        Assert.Equal(90, alert.Score);
    }

    [Fact]
    public void AWatchlistedPilotJoiningAnAlertedFleet_AlertsRightAway_ButOnlyOnce()
    {
        var gate = new EntryAlertGate();
        var members = new List<TrackedHostile> { Pilot("A", 40, "r1", T0), Pilot("B", 40, "r1", T0) };
        Assert.Single(gate.Decide(members, In(Fleet("f:1", members)), NoRank, T0));

        var dropper = Pilot("Dropper", 60, "r2", T0.AddMinutes(1), new ThreatWatchEntry { Name = "Dropper" });
        var joined = new List<TrackedHostile>(members) { dropper };
        var alert = Assert.Single(gate.Decide([dropper], In(Fleet("f:1", joined)), NoRank, T0.AddMinutes(1)));
        Assert.Equal(EntryAlertReason.Watchlist, alert.Reason);
        Assert.Equal("Dropper", alert.Pilot.Name);

        Assert.Empty(gate.Decide([dropper], In(Fleet("f:1", joined)), NoRank, T0.AddMinutes(2)));
    }

    [Fact]
    public void APilotAbsorbedIntoAFleet_KeepsTheFleetQuiet_AndAFleetBackAfterAQuietSpell_AlertsAgain()
    {
        var gate = new EntryAlertGate();
        var solo = Pilot("Lone", 50, "r1", T0);
        Assert.Single(gate.Decide([solo], _ => null, NoRank, T0));

        // Lone is now in a fleet with two pilots seen alone in a separate report: the fleet is new.
        var mates = new List<TrackedHostile> { Pilot("A", 40, "r2", T0.AddMinutes(2)), Pilot("B", 40, "r2", T0.AddMinutes(2)) };
        var fleet = Fleet("f:1", [solo, .. mates]);
        Assert.Empty(gate.Decide([Pilot("Lone", 50, "r2", T0.AddMinutes(2)), .. mates], In(fleet), NoRank, T0.AddMinutes(2)));

        // Unseen for half an hour, back: alerts again.
        var back = Assert.Single(gate.Decide(mates, In(fleet), NoRank, T0.AddMinutes(40)));
        Assert.Equal(EntryAlertReason.New, back.Reason);
    }

    [Fact]
    public void TwoSoloPilots_InSeparateReports_AlertSeparately()
    {
        var gate = new EntryAlertGate();
        var alerts = gate.Decide([Pilot("A", 40, "r1", T0), Pilot("B", 40, "r2", T0)], _ => null, NoRank, T0);
        Assert.Equal(["p:A", "p:B"], alerts.Select(a => a.Key).Order());
    }
}
