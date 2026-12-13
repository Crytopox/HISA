using System.Text;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;
using Hisa.Services.ThreatIntel;

namespace Hisa.Services.Tests;

/// <summary>
/// Real data from 2026-12-12 18:30-23:00 UTC (Wicked Creek, Scalding Pass, Insmother): one alliance's ~150-pilot
/// Kikimora fleet fought in KZFV-4 (21:31-21:35), then 2-KPW6 (21:47) and 1V-LI2 (21:51). The tracker showed it as many
/// separate groups and solo pilots.
/// </summary>
public sealed class ThreatReplayKikiTests(ITestOutputHelper output) : IDisposable
{
    internal const string FixtureFile = "threat-replay-2026-12-12-kiki.json";
    /// <summary>The Kikimora fleet's alliance on the fixture's killmails.</summary>
    internal const long KikiAlliance = 1900696668;
    private readonly List<ThreatReplayFixture> _fixtures = [];

    private ThreatReplayFixture Fixture(string? at = null)
    {
        var f = new ThreatReplayFixture { FileName = FixtureFile }.Read(at);
        _fixtures.Add(f);
        return f;
    }

    [Theory]
    [InlineData("2026-12-12T21:36:00Z")] // just after KZFV-4
    [InlineData(null)]                    // 21:56, after 1V-LI2
    public async Task Fixture_ReplaysAndReportsUnits(string? at)
    {
        var fixture = Fixture(at);
        var tracker = await fixture.ReplayAsync();
        Assert.NotEmpty(fixture.Sightings);
        Assert.NotEmpty(fixture.Participants);
        Assert.NotEmpty(tracker.GetUnits());
        output.WriteLine(Dump(tracker, fixture));
    }

    /// <summary>
    /// Replays the fixture every <paramref name="stepMinutes"/> from <paramref name="from"/> to <paramref name="to"/>, carrying
    /// fleet linking's state from one time to the next as the live tracker does (it recomputes every few seconds).
    /// </summary>
    private async Task<(HostileTrackerService Tracker, ThreatReplayFixture Fixture)> ReplayProgressivelyAsync(
        string from = "2026-12-12T21:30:00Z", string to = "2026-12-12T21:56:00Z", double stepMinutes = 1)
    {
        FleetLinkState? state = null;
        var (start, end) = (ThreatReplayFixture.ParseUtc(from), ThreatReplayFixture.ParseUtc(to));
        HostileTrackerService? tracker = null;
        ThreatReplayFixture? fixture = null;
        for (var at = start; at <= end; at = at.AddMinutes(stepMinutes))
        {
            fixture?.Dispose();
            _fixtures.Remove(fixture!);
            fixture = Fixture(at.ToString("O"));
            tracker = await fixture.ReplayAsync(state);
            state = tracker.FleetState;
        }

        return (tracker!, fixture!);
    }

    [Fact]
    public async Task KikiFleet_ProgressiveReplay_IsOneFleet()
    {
        var (tracker, fixture) = await ReplayProgressivelyAsync();
        output.WriteLine(Dump(tracker, fixture));
        var kiki = fixture.Participants.Where(p => p.AllianceId == KikiAlliance).Select(p => p.CharacterId).ToHashSet();
        var units = tracker.GetUnits();
        var kikiUnits = units.Where(u => u.ActiveMembers.Any(m => m.CharacterId is { } id && kiki.Contains(id))).ToList();
        var fleet = kikiUnits.MaxBy(u => u.ActiveMembers.Count)!;

        Assert.True(fleet.IsMergedFleet);
        var tracked = kikiUnits.Sum(u => u.ActiveMembers.Count);
        Assert.True(fleet.ActiveMembers.Count >= tracked * 0.9, $"fleet holds {fleet.ActiveMembers.Count} of {tracked} tracked Kiki pilots");
        Assert.True(kikiUnits.Count <= 3, $"{kikiUnits.Count} Kiki units: {string.Join(", ", kikiUnits.Select(u => u.Name))}");
        // Every pilot is in exactly one unit.
        var everyone = units.SelectMany(u => u.ActiveMembers.Select(m => m.Name)).ToList();
        Assert.Equal(everyone.Count, everyone.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        // Fleet members point at the fleet.
        Assert.All(fleet.ActiveMembers, m => Assert.Equal(fleet.Key, tracker.GetHostile(m.Name)!.GroupKey));
        Assert.Contains(tracker.GetGroups(), g => g.UnitKey == fleet.UnitKey);
        Assert.DoesNotContain(tracker.GetGroups(), g => fleet.MergedFrom.Contains(g.UnitKey) && g.UnitKey != fleet.UnitKey);
    }

    [Fact]
    public async Task KikiFleet_StaysOneEntryAllEvening()
    {
        FleetLinkState? state = null;
        var keys = new List<string>();
        for (var at = ThreatReplayFixture.ParseUtc("2026-12-12T21:36:00Z"); at <= ThreatReplayFixture.ParseUtc("2026-12-12T22:20:00Z"); at = at.AddMinutes(1))
        {
            using var fixture = new ThreatReplayFixture { FileName = FixtureFile }.Read(at.ToString("O"));
            var tracker = await fixture.ReplayAsync(state);
            state = tracker.FleetState;
            var kiki = fixture.Participants.Where(p => p.AllianceId == KikiAlliance).Select(p => p.CharacterId).ToHashSet();
            int KikiIn(HostileGroupView u) => u.ActiveMembers.Count(m => m.CharacterId is { } id && kiki.Contains(id));
            var kikiUnits = tracker.GetUnits().Where(u => KikiIn(u) > 0).ToList();
            var fleet = kikiUnits.MaxBy(KikiIn)!;
            var tracked = kikiUnits.Sum(KikiIn);
            var detached = kikiUnits.Where(u => u.ParentKey == fleet.UnitKey).ToList();
            var apart = kikiUnits.Where(u => u != fleet && u.ParentKey is null).ToList();
            output.WriteLine($"{at:HH:mm} {fleet.UnitKey} {fleet.Name}: {KikiIn(fleet)}/{tracked} tracked Kiki, size {fleet.ActiveSize}, "
                             + $"{detached.Count} detached [{string.Join("; ", detached.Select(d => d.Detachment!.Describe(fleet.Name)))}], "
                             + $"{apart.Count} apart [{string.Join("; ", apart.Select(u => $"{u.Name}{(u.ReleasedFrom is null ? "" : " (released)")}"))}]");
            keys.Add(fleet.UnitKey);
            Assert.True(KikiIn(fleet) + detached.Sum(KikiIn) >= tracked * 0.9, $"{at:HH:mm}: the fleet and its parts hold {KikiIn(fleet) + detached.Sum(KikiIn)} of {tracked}");
        }

        Assert.Single(keys.Distinct());
    }

    [Fact]
    public async Task KikiFleet_IsNamedAfterItsLikelyFc_AndTheNameSettles()
    {
        FleetLinkState? state = null;
        var names = new List<(DateTime At, string Key, string Leader, string Basis, double Likelihood, string Why)>();
        for (var at = ThreatReplayFixture.ParseUtc("2026-12-12T21:31:00Z"); at <= ThreatReplayFixture.ParseUtc("2026-12-12T22:20:00Z"); at = at.AddMinutes(1))
        {
            using var fixture = new ThreatReplayFixture { FileName = FixtureFile }.Read(at.ToString("O"));
            var tracker = await fixture.ReplayAsync(state);
            state = tracker.FleetState;
            var kiki = fixture.Participants.Where(p => p.AllianceId == KikiAlliance).Select(p => p.CharacterId).ToHashSet();
            var fleet = tracker.GetUnits().Where(u => !u.IsSolo)
                .MaxBy(u => u.ActiveMembers.Count(m => m.CharacterId is { } id && kiki.Contains(id)));
            if (fleet?.Leader is not { } leader || !fleet.ActiveMembers.Any(m => m.CharacterId is { } id && kiki.Contains(id))) continue;
            names.Add((at, fleet.UnitKey, leader.Pilot.Name, leader.Basis.ToString(), leader.Likelihood, string.Join(", ", leader.Reasons.Take(3))));
        }

        foreach (var n in names) output.WriteLine($"{n.At:HH:mm} {n.Key} {n.Leader} ({n.Basis} {n.Likelihood:0.00}: {n.Why})");
        Assert.NotEmpty(names);
        // The name is always there from the first pass, and once the fleet is formed it changes rarely.
        var changes = names.Zip(names.Skip(1)).Count(p => p.First.Leader != p.Second.Leader);
        output.WriteLine($"leader changes: {changes}");
        Assert.True(changes <= 4, $"the fleet's name changed {changes} times");
    }

    [Fact]
    public async Task KikiFleet_RosterKillsAndLosses_AreDistinct()
    {
        var (tracker, fixture) = await ReplayProgressivelyAsync();
        var kiki = fixture.Participants.Where(p => p.AllianceId == KikiAlliance).Select(p => p.CharacterId).ToHashSet();
        var units = tracker.GetUnits();
        var fleet = units.Where(u => u.IsMergedFleet).MaxBy(u => u.ActiveMembers.Count(m => m.CharacterId is { } id && kiki.Contains(id)))!;
        var roster = fleet.Roster!;
        var kikiMails = fixture.Participants.Where(p => p.AllianceId == KikiAlliance && !p.IsVictim).Select(p => p.KillmailId).ToHashSet();

        // Kills: each killmail once, and exactly the fleet's mails.
        Assert.Equal(roster.KillmailIds.Count, roster.KillmailIds.Distinct().Count());
        Assert.Equal(roster.KillmailCount, roster.KillmailIds.Count);
        Assert.Equal(kikiMails.Order(), roster.KillmailIds.Order());
        Assert.Equal(fleet.Session!.KillmailIds.Count, fleet.Session.KillmailIds.Distinct().Count());
        // Pilots: everyone of the alliance on those mails, each once.
        Assert.Equal(kiki.Count, roster.Known);
        Assert.Equal(roster.Members.Count, roster.Members.Select(m => m.CharacterId).Distinct().Count());
        // Losses: each loss mail once (the fixture's victims are all friendlies, so the fleet lost nothing seen live).
        var lossMails = fixture.Participants.Where(p => p.IsVictim && roster.Members.Any(m => m.CharacterId == p.CharacterId))
            .Select(p => p.KillmailId).ToHashSet();
        Assert.Equal(lossMails.Order(), roster.LossKillmailIds.Order());
        Assert.Equal(roster.LossKillmailIds.Count, roster.LossKillmailIds.Distinct().Count());
        // No other unit counts the fleet's kills again.
        foreach (var other in units.Where(u => u != fleet && u.Roster is not null))
            Assert.Empty(other.Roster!.KillmailIds.Intersect(kikiMails));
        // Size and doctrine: each pilot once.
        Assert.InRange(fleet.ActiveSize, roster.StrengthNow, kiki.Count);
        Assert.True(fleet.Doctrine.Sum(d => d.Count) <= kiki.Count);
        Assert.True(fleet.SizeRange.Min <= fleet.ActiveSize && fleet.ActiveSize <= fleet.SizeRange.Max);
    }

    /// <summary>Unit counts and the units holding Kiki-alliance pilots, for the report.</summary>
    internal static string Dump(HostileTrackerService tracker, ThreatReplayFixture fixture)
    {
        var now = fixture.NowUtc;
        var kiki = fixture.Participants.Where(p => p.AllianceId == KikiAlliance).Select(p => p.CharacterId).ToHashSet();
        var units = tracker.GetUnits();
        var groups = units.Where(u => !u.IsSolo).ToList();
        var solos = units.Where(u => u.IsSolo).ToList();
        bool IsKiki(HostileGroupView u) => u.ActiveMembers.Any(m => m.CharacterId is { } id && kiki.Contains(id));
        var sb = new StringBuilder();
        sb.AppendLine($"now {now:u}: units {units.Count} = groups {groups.Count} + solos {solos.Count}; Kiki units {units.Count(IsKiki)} (groups {groups.Count(IsKiki)}, solos {solos.Count(IsKiki)}); Kiki pilots tracked {tracker.GetActiveHostiles(TimeSpan.FromHours(6)).Count(h => h.CharacterId is { } id && kiki.Contains(id))} of {kiki.Count} on mails");
        foreach (var g in units.Where(u => !u.IsSolo || IsKiki(u)).OrderByDescending(g => g.ActiveSize))
        {
            sb.AppendLine($"== {(g.IsSolo ? "solo" : "group")} {g.Name} key={g.UnitKey}{(g.IsMergedFleet ? $" fleet={g.FleetKey}" : "")} active={g.ActiveSize} together={g.TogetherNow} members={g.ActiveMembers.Count} kiki={g.ActiveMembers.Count(m => m.CharacterId is { } id && kiki.Contains(id))} alliance={g.DominantAllianceId} last={g.LastSighting.SystemName} {(now - g.LastSighting.TimestampUtc).TotalMinutes:0}m");
            if (g.MergedFrom.Count > 0)
                sb.AppendLine($"   merged {g.MergedFrom.Count} units ({g.MergeConfidence:0.00}): {string.Join(", ", g.MergedFrom)}; why: {string.Join("; ", g.MergeReasons)}");
            if (g.PossibleLinks.Count > 0) sb.AppendLine($"   possible: {string.Join("; ", g.PossibleLinks)}");
            if (g.AlliedHints.Count > 0) sb.AppendLine($"   allied: {string.Join("; ", g.AlliedHints)}");
            if (g.Roster is { } r) sb.AppendLine($"   roster: known {r.Known} active {r.Active} lost {r.Lost} mails {r.KillmailCount} last {r.LastMailTotal}");
            sb.AppendLine($"   size {g.SizeRange}; doctrine {string.Join(", ", g.Doctrine.Select(d => $"{d.ShipTypeId}x{d.Count}"))}; trail {string.Join(" > ", g.Trail.Where(t => now - t.TimestampUtc <= TimeSpan.FromHours(1)).Select(t => t.SystemName).Distinct())}");
        }

        return sb.ToString();
    }

    public void Dispose()
    {
        foreach (var f in _fixtures) f.Dispose();
    }
}
