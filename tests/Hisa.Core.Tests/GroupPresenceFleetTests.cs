using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class GroupPresenceFleetTests
{
    private static readonly DateTime Now = new(2026, 12, 12, 22, 0, 0, DateTimeKind.Utc);

    private static HostileSighting S(string name, long id, double minutesAgo, string key, bool victim = false) => new()
    {
        CharacterId = id, Name = name, SystemId = 100, SystemName = "KZFV-4", TimestampUtc = Now.AddMinutes(-minutesAgo),
        Source = HostileSightingSource.Killmail, ReportKey = key, ReportedCount = 140, IsVictim = victim
    };

    private static TrackedHostile Member(string name, long id, params HostileSighting[] sightings) => new()
    {
        Name = name, CharacterId = id, LastSighting = sightings.MaxBy(s => s.TimestampUtc)!,
        RecentSightings = sightings.OrderByDescending(s => s.TimestampUtc).ToList()
    };

    [Fact]
    public void AReshippedMember_OnAMailWithTheirFleet_IsBackWithTheOthers()
    {
        // B died at -30 and is back on a 140-pilot mail at -10; of their crew only B was recorded on it, but their fleet was.
        var a = Member("A", 1, S("A", 1, 40, "km:1"), S("A", 1, 8, "km:3"));
        var b = Member("B", 2, S("B", 2, 40, "km:1"), S("B", 2, 30, "km:2", victim: true), S("B", 2, 10, "km:9"));
        int? Near(long x, long y, int max) => 0;

        var crewOnly = GroupPresence.Evaluate([a, b], Near, Now);
        Assert.StartsWith("died", crewOnly.Away["B"]);

        var withFleet = GroupPresence.Evaluate([a, b], Near, Now, fleetSharedReports: new HashSet<string> { "km:9" });
        Assert.Empty(withFleet.Away);
        Assert.Equal(2, Assert.Single(withFleet.Gangs).Members.Count);
    }
}
