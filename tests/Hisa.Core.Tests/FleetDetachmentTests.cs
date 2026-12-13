using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class FleetDetachmentTests
{
    private static readonly DateTime T0 = new(2026, 12, 12, 21, 0, 0, DateTimeKind.Utc);
    private const int CovOps = 11182;
    private static readonly Func<long, int?> GroupOf = t => t == CovOps ? EveShipGroups.CovertOps : EveShipGroups.Destroyer;

    /// <summary>Systems 1..30 in a line: the distance is the difference.</summary>
    private static int? Line(long a, long b, int max) => Math.Abs(a - b) is var d && d <= max ? (int)d : null;

    private static int _report;

    private static HostileSighting Seen(long pilot, long system, double minute, int ship, string report) => new()
    {
        CharacterId = pilot, Name = $"P{pilot}", SystemId = system, SystemName = $"S{system}", TimestampUtc = T0.AddMinutes(minute),
        Source = HostileSightingSource.Intel, ReportKey = report, ShipTypeId = ship
    };

    /// <summary>A part of <paramref name="size"/> pilots seen at each (system, minute) stop.</summary>
    private static DetachPart Part(string key, int size, params (long System, double Minute)[] stops) => PartIn(key, size, 49710, false, stops);

    private static DetachPart PartIn(string key, int size, int ship, bool crew, params (long System, double Minute)[] stops)
    {
        var baseId = Math.Abs(key.GetHashCode() % 10000) * 100L;
        // One intel line per stop names the whole part.
        var reports = stops.Select(_ => $"r{Interlocked.Increment(ref _report)}").ToList();
        var members = Enumerable.Range(0, size).Select(i =>
        {
            var sightings = stops.Select((s, n) => Seen(baseId + i, s.System, s.Minute, ship, reports[n])).OrderByDescending(s => s.TimestampUtc).ToList();
            return new TrackedHostile { Name = $"P{baseId + i}", CharacterId = baseId + i, LastSighting = sightings[0], RecentSightings = sightings };
        }).ToList();
        var evidence = members.SelectMany(m => m.RecentSightings).ToList();
        return new DetachPart(key, members, evidence.MaxBy(s => s.TimestampUtc)!, evidence, crew);
    }

    private static DetachResult Split(DateTime now, long? previousMain, Func<TrackedHostile, bool>? cyno, params DetachPart[] parts) =>
        FleetDetachment.Split(parts, previousMain, Line, GroupOf, cyno, now);

    [Fact]
    public void AFleetOnTheMove_KeepsPartsWhoseReportsLagBehind()
    {
        var main = Part("g:1", 10, (1, 0), (2, 10));
        var lagging = Part("g:2", 4, (1, 2), (1, 8));

        var result = Split(T0.AddMinutes(11), null, null, main, lagging);

        Assert.Equal(2, result.MainSystemId);
        Assert.True(result.Main.Contains("g:2"), $"main {string.Join(",", result.Main)} released {string.Join(",", result.Released)} detached {result.Detached.Count}");
        Assert.Empty(result.Detached);
    }

    [Fact]
    public void AScoutAhead_DetachesOnTheSecondSighting_AndRejoinsWhenWithTheFleetAgain()
    {
        var main = Part("g:1", 10, (1, 0), (2, 10));

        // One sighting two jumps ahead is not enough yet.
        var once = Split(T0.AddMinutes(11.5), null, null, main, Part("p:scout", 1, (2, 9), (4, 11)));
        Assert.Contains("p:scout", once.Main);

        var twice = Split(T0.AddMinutes(13.5), null, null, main, Part("p:scout", 1, (2, 9), (4, 11), (4, 13)));
        var squad = Assert.Single(twice.Detached);
        Assert.Equal(["p:scout"], squad.UnitKeys);
        Assert.Equal(DetachRole.Scout, squad.Detachment.Role);
        Assert.Equal(2, squad.Detachment.Jumps);
        Assert.Contains("2j ahead", squad.Detachment.Describe("Fleet"));

        // Seen with the fleet again: back in it.
        var back = Split(T0.AddMinutes(16), 2, null, Part("g:1", 10, (1, 0), (2, 10), (2, 15)), Part("p:scout", 1, (2, 9), (4, 11), (4, 13), (2, 15)));
        Assert.Empty(back.Detached);
        Assert.Contains("p:scout", back.Main);
    }

    [Fact]
    public void AScoutRunningAheadOfAMovingFleet_StaysDetached_WithoutFlicker()
    {
        // The fleet takes a gate every 3 minutes; its scout is reported two jumps ahead a minute after each move,
        // so the fleet keeps arriving where the scout was a few minutes earlier.
        var states = new List<bool>();
        for (var minute = 4.5; minute <= 30; minute += 0.5)
        {
            var fleetStops = Enumerable.Range(1, 9).Where(k => 3 * k <= minute).Select(k => ((long)k, 3.0 * k)).ToArray();
            var scoutStops = Enumerable.Range(1, 9).Where(k => 3 * k + 1 <= minute).Select(k => ((long)k + 2, 3.0 * k + 1)).ToArray();
            var fleet = Part("g:1", 10, fleetStops);
            var scout = PartIn("p:scout", 1, CovOps, false, scoutStops);
            var result = Split(T0.AddMinutes(minute), fleetStops[^1].Item1, null, fleet, scout);
            states.Add(result.Detached.Count > 0);
        }

        var flips = states.Zip(states.Skip(1)).Count(p => p.First != p.Second);
        Assert.True(flips <= 1, $"detached state flipped {flips} times: {string.Join("", states.Select(d => d ? 'D' : '.'))}");
        Assert.True(states[^1]);
    }

    [Fact]
    public void OneSightingAway_DetachesOnceItHasHeldForFiveMinutes()
    {
        var main = Part("g:1", 10, (2, 0), (2, 10));
        var straggler = Part("p:x", 1, (2, 5), (3, 8));

        Assert.Empty(Split(T0.AddMinutes(10), null, null, main, straggler).Detached);
        Assert.Single(Split(T0.AddMinutes(13.5), null, null, main, straggler).Detached);
    }

    [Fact]
    public void TheFleetMovingToTheSquad_MergesItBack()
    {
        var squad = Part("g:2", 3, (5, 0), (5, 6), (5, 12));
        Assert.Single(Split(T0.AddMinutes(12), null, null, Part("g:1", 10, (3, 0), (3, 11)), squad).Detached);

        var arrived = Split(T0.AddMinutes(16), 3, null, Part("g:1", 10, (3, 0), (3, 11), (5, 15)), squad);

        Assert.Equal(5, arrived.MainSystemId);
        Assert.Empty(arrived.Detached);
    }

    [Fact]
    public void FarOut_APartNeedsEvidenceThatGrowsWithDistance()
    {
        var main = Part("g:1", 10, (1, 0), (2, 10));
        bool Cyno(TrackedHostile _) => true;

        // 7 jumps out with nothing pointing at the fleet: on its own.
        var plain = Split(T0.AddMinutes(14), null, null, main, Part("p:far", 1, (9, 11), (9, 13)));
        Assert.Equal(["p:far"], plain.Released);

        // The fleet's suspected cyno, ahead on its path: enough at 5 jumps, not at 7...
        Assert.Single(Split(T0.AddMinutes(14), null, Cyno, main, Part("p:near", 1, (7, 11), (7, 13))).Detached);
        Assert.Equal(["p:far"], Split(T0.AddMinutes(14), null, Cyno, main, Part("p:far", 1, (9, 11), (9, 13))).Released);

        // ...where it also takes a scouting hull.
        var far = Split(T0.AddMinutes(14), null, Cyno, main, PartIn("p:far", 1, CovOps, false, (9, 11), (9, 13)));
        var squad = Assert.Single(far.Detached);
        Assert.Equal(DetachRole.Cyno, squad.Detachment.Role);
        Assert.Equal(7, squad.Detachment.Jumps);
        Assert.InRange(squad.Detachment.Confidence, 0.5, 0.95);

        Assert.True(FleetDetachment.Needed(4) < FleetDetachment.Needed(6));
        Assert.Equal(0, FleetDetachment.Needed(3));
    }

    [Fact]
    public void TheMainBody_StaysPutUnlessAnotherPartIsClearlyBigger()
    {
        var a = Part("g:1", 5, (2, 0), (2, 10));
        var b = Part("g:2", 6, (3, 0), (3, 10));

        Assert.Equal(2, Split(T0.AddMinutes(11), 2, null, a, b).MainSystemId);
        Assert.Equal(3, Split(T0.AddMinutes(11), 2, null, a, Part("g:2", 9, (3, 0), (3, 10))).MainSystemId);
    }
}
