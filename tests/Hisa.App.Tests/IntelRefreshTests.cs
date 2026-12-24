using Avalonia.Headless.XUnit;
using Hisa.App;
using Hisa.Core.Models;

namespace Hisa.App.Tests;

public sealed class IntelRefreshTests
{
    private static IntelSystemSnapshot Snapshot(long id, params string[] hostiles) => new()
    {
        SolarSystemId = id,
        SolarSystemName = $"S{id}",
        LastUpdatedUtc = DateTime.UtcNow,
        LastChannelName = "intel",
        LastReporterName = "scout",
        LastMessageText = "x",
        ShipClasses = [],
        ShipNames = [],
        ShipTypeIds = [],
        Alerts = [],
        HostilePilotNames = [.. hostiles],
        RecentReports = [],
        HostileScore = hostiles.Length,
        IsClear = false
    };

    [AvaloniaFact]
    public void SnapshotChange_CountsOnlyWhenItTouchesTheOpenMap()
    {
        var onMap = new HashSet<long> { 1, 2 };
        var a = Snapshot(1, "Pilot A");
        var kill = Snapshot(99); // a kill far away: no pilots named, not on the map
        var before = new Dictionary<long, IntelSystemSnapshot> { [1] = a };

        Assert.False(MainWindowViewModel.IntelSnapshotChangeMatters(before, new Dictionary<long, IntelSystemSnapshot>(before), onMap));
        Assert.False(MainWindowViewModel.IntelSnapshotChangeMatters(before, new Dictionary<long, IntelSystemSnapshot> { [1] = a, [99] = kill }, onMap));
        // A new report on the map, a system on the map dropping out, or pilots named anywhere (they may have moved).
        Assert.True(MainWindowViewModel.IntelSnapshotChangeMatters(before, new Dictionary<long, IntelSystemSnapshot> { [1] = a, [2] = Snapshot(2) }, onMap));
        Assert.True(MainWindowViewModel.IntelSnapshotChangeMatters(before, new Dictionary<long, IntelSystemSnapshot>(), onMap));
        Assert.True(MainWindowViewModel.IntelSnapshotChangeMatters(before, new Dictionary<long, IntelSystemSnapshot> { [1] = a, [50] = Snapshot(50, "Pilot A") }, onMap));
        // Region overview: no system map, nothing to rebuild.
        Assert.False(MainWindowViewModel.IntelSnapshotChangeMatters(before, new Dictionary<long, IntelSystemSnapshot> { [2] = Snapshot(2) }, null));
    }

    [AvaloniaFact]
    public void SameIconKeys_ComparesContentNotInstances()
    {
        var a = new Dictionary<long, IReadOnlyList<string>> { [1] = ["skull", "crosshair"] };
        Assert.True(MainWindowViewModel.SameIconKeys(a, new Dictionary<long, IReadOnlyList<string>> { [1] = ["skull", "crosshair"] }));
        Assert.False(MainWindowViewModel.SameIconKeys(a, new Dictionary<long, IReadOnlyList<string>> { [1] = ["skull"] }));
        Assert.False(MainWindowViewModel.SameIconKeys(a, new Dictionary<long, IReadOnlyList<string>> { [2] = ["skull", "crosshair"] }));
    }

    [AvaloniaFact]
    public void SameThreats_ComparesWhatTheBadgeShows()
    {
        SystemThreatSummary Summary(int score, string description) => new(score, ThreatLevel.High, ThreatArchetype.None, "Pilot A")
        {
            Description = description,
            PilotScores = new Dictionary<string, (int, ThreatLevel)>(StringComparer.OrdinalIgnoreCase) { ["Pilot A"] = (score, ThreatLevel.High) }
        };

        var a = new Dictionary<long, SystemThreatSummary> { [1] = Summary(70, "High · camping 5m") };
        Assert.True(MainWindowViewModel.SameThreats(a, new Dictionary<long, SystemThreatSummary> { [1] = Summary(70, "High · camping 5m") }));
        Assert.False(MainWindowViewModel.SameThreats(a, new Dictionary<long, SystemThreatSummary> { [1] = Summary(71, "High · camping 5m") }));
        Assert.False(MainWindowViewModel.SameThreats(a, new Dictionary<long, SystemThreatSummary> { [1] = Summary(70, "High · camping 6m") }));
        Assert.False(MainWindowViewModel.SameThreats(a, new Dictionary<long, SystemThreatSummary>()));
    }
}
