using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class FleetLinkerTests
{
    private static readonly DateTime T0 = new(2026, 12, 12, 21, 0, 0, DateTimeKind.Utc);

    /// <summary>Systems on a line: system ids n and m are |n - m| jumps apart.</summary>
    private static int? Line(long a, long b, int max) => Math.Abs(a - b) <= max ? (int)Math.Abs(a - b) : null;

    private sealed record Crew(string Key, long Alliance, long Corp, long[] Pilots, DateTime FirstSeen, bool Solo = false);

    /// <summary>A killmail at <paramref name="minute"/> in <paramref name="system"/>, attacked by these crews (and dying: victim).</summary>
    private sealed record Mail(long Id, double Minute, long System, Crew[] Attackers, Crew? Victim = null, int Extra = 0, long ExtraAlliance = 0, int? ExtraShip = null)
    {
        /// <summary>A few pilots of another crew also on the mail (the first <c>Count</c> of them).</summary>
        public (Crew Crew, int Count)? Partial { get; init; }
        /// <summary>Which of the victim crew's pilots died.</summary>
        public int VictimIndex { get; init; }
    }

    private sealed class Scenario
    {
        public List<Crew> Crews { get; } = [];
        public List<Mail> Mails { get; } = [];
        public List<(Crew Crew, double Minute, long System, string Report)> Intel { get; } = [];
        public FleetLinkState State { get; set; } = FleetLinkState.Empty;
        public Func<int, int?>? ShipGroups { get; init; }

        public Crew Add(string key, long alliance, long corp, int pilots, double firstSeenMinute = 0, bool solo = false)
        {
            var id = 1000L * (Crews.Count + 1);
            var crew = new Crew(key, alliance, corp, Enumerable.Range(0, pilots).Select(i => id + i).ToArray(), T0.AddMinutes(firstSeenMinute), solo);
            Crews.Add(crew);
            return crew;
        }

        public FleetLinkResult At(double minute)
        {
            var now = T0.AddMinutes(minute);
            var mails = Mails.Where(m => T0.AddMinutes(m.Minute) <= now).ToList();
            var units = Crews.Select(c => new FleetUnit(c.Key, c.Key, c.Pilots.ToHashSet(), c.FirstSeen, c.Corp, c.Alliance,
                    mails.Where(m => m.Attackers.Contains(c) || m.Victim == c || m.Partial?.Crew == c)
                        .Select(m => new FleetStop(T0.AddMinutes(m.Minute), m.System, $"km:{m.Id}", true))
                        .Concat(Intel.Where(i => i.Crew == c && T0.AddMinutes(i.Minute) <= now)
                            .Select(i => new FleetStop(T0.AddMinutes(i.Minute), i.System, i.Report, false)))
                        .ToList(), c.Solo))
                .Where(u => u.Stops.Count > 0).ToList();
            var killmails = mails.Select(m => new FleetKillmail(m.Id, T0.AddMinutes(m.Minute), m.System,
                m.Attackers.SelectMany(c => c.Pilots.Select(p => new FleetKillmailPilot(p, c.Corp, c.Alliance)))
                    .Concat(m.Partial is { } part ? part.Crew.Pilots.Take(part.Count).Select(p => new FleetKillmailPilot(p, part.Crew.Corp, part.Crew.Alliance)) : [])
                    .Concat(Enumerable.Range(0, m.Extra).Select(i => new FleetKillmailPilot(900_000 + m.Id * 100 + i, 9, m.ExtraAlliance, m.ExtraShip)))
                    .ToList(),
                m.Victim is { } v ? new FleetKillmailPilot(v.Pilots[m.VictimIndex], v.Corp, v.Alliance) : new FleetKillmailPilot(1, 2, 3))).ToList();
            var result = FleetLinker.Link(units, killmails, State, Line, now, shipGroupOf: ShipGroups);
            State = result.State;
            return result;
        }
    }

    private static LinkedFleet FleetOf(FleetLinkResult result, Crew crew) => result.Fleets.Single(f => f.UnitKeys.Contains(crew.Key));

    [Fact]
    public void FiveCrewsOfOneAlliance_EachOnPartOfTheMails_MergeWithinThreeMails()
    {
        var s = new Scenario();
        var (a, b, c, d, e) = (s.Add("g:1", 1, 11, 6), s.Add("g:2", 1, 12, 5), s.Add("g:3", 1, 13, 7), s.Add("g:4", 1, 14, 4), s.Add("g:5", 1, 15, 5));
        // Each crew lands on 40-50% of the ten mails; no two crews are on all the same ones.
        Crew[][] onMail = [[a, b, c], [c, d], [d, e, a], [a, b], [b, c, e], [a, d], [c, e], [b, d], [a, c], [d, e]];
        for (var i = 0; i < onMail.Length; i++) s.Mails.Add(new Mail(i + 1, i * 2, 100 + i % 2, onMail[i]));

        for (var i = 0; i < onMail.Length; i++)
        {
            var result = s.At(i * 2 + 0.5);
            if (i < 2) continue;
            var fleet = FleetOf(result, a);
            Assert.True(fleet.UnitKeys.Count == 5, $"after mail {i + 1}: {string.Join(", ", fleet.UnitKeys)}");
            Assert.True(fleet.Confidence >= FleetLinkOptions.Default.MergeAt);
            Assert.NotEmpty(fleet.Reasons);
        }
    }

    [Fact]
    public void OneAllianceEightJumpsApart_NeverMerges()
    {
        var s = new Scenario();
        var (a, b) = (s.Add("g:1", 1, 11, 5), s.Add("g:2", 1, 11, 5));
        for (var i = 0; i < 10; i++)
        {
            s.Mails.Add(new Mail(i * 2 + 1, i * 2, 100, [a]));
            s.Mails.Add(new Mail(i * 2 + 2, i * 2 + 0.5, 108, [b]));
        }

        for (var minute = 1.0; minute <= 25; minute += 1)
        {
            var result = s.At(minute);
            Assert.NotEqual(FleetOf(result, a).Key, FleetOf(result, b).Key);
            Assert.DoesNotContain(result.Pairs, p => p.Status == FleetLinkStatus.Merged);
        }
    }

    [Fact]
    public void OppositeSidesOfAMail_NeverMerge()
    {
        var s = new Scenario();
        // B's alliance is unknown, so nothing caps their score; but A killed one of B (not one of its own: no friendly fire).
        var (a, b) = (s.Add("g:1", 1, 11, 5), s.Add("g:2", 0, 12, 5));
        s.Mails.Add(new Mail(1, 0, 100, [a], Victim: b));
        for (var i = 1; i < 6; i++) s.Mails.Add(new Mail(i + 1, i * 2, 100, [a, b]));
        s.Intel.Add((a, 3, 100, "intel:1"));
        s.Intel.Add((b, 3, 100, "intel:1"));

        for (var minute = 0.5; minute <= 12; minute += 1)
        {
            var result = s.At(minute);
            Assert.NotEqual(FleetOf(result, a).Key, FleetOf(result, b).Key);
            Assert.Contains(result.Pairs, p => p.Veto?.Contains("opposite sides") == true);
        }
    }

    [Fact]
    public void AnotherAllianceOnTheSameSide_GetsAHintOnly()
    {
        var s = new Scenario();
        var (a, y) = (s.Add("g:1", 1, 11, 6), s.Add("g:2", 2, 21, 4));
        for (var i = 0; i < 5; i++) s.Mails.Add(new Mail(i + 1, i * 3, 100, [a, y]));

        var result = s.At(12.5);

        Assert.NotEqual(FleetOf(result, a).Key, FleetOf(result, y).Key);
        Assert.DoesNotContain(result.Pairs, p => p.Status == FleetLinkStatus.Merged);
        Assert.Empty(FleetOf(result, a).PossibleLinks);
        var hint = Assert.Single(FleetOf(result, a).AlliedHints);
        Assert.Equal(2, hint.AllianceId);
        Assert.Equal(5, hint.Mails);
        Assert.Equal(1, Assert.Single(FleetOf(result, y).AlliedHints).AllianceId);

        // The hint fades 30 minutes after its last mail.
        Assert.Single(FleetOf(s.At(40), a).AlliedHints);
        Assert.Empty(FleetOf(s.At(43), a).AlliedHints);
    }

    [Fact]
    public void AllianceHint_IgnoresSinglePilotsAndAreaWeaponMisfires()
    {
        const int Bomber = 32000;
        var s = new Scenario { ShipGroups = t => t == Bomber ? EveShipGroups.StealthBomber : EveShipGroups.Destroyer };
        var a = s.Add("g:1", 1, 11, 10);
        var friend = s.Add("g:9", 3, 31, 1);
        for (var i = 0; i < 5; i++)
        {
            // One alliance-2 pilot per mail: an outlier. Three alliance-3 bombers on a kill of their own alliance: a misfire.
            s.Mails.Add(new Mail(i + 1, i * 3, 100, [a], Victim: friend, Extra: 1, ExtraAlliance: 2));
            s.Mails.Add(new Mail(i + 100, i * 3 + 1, 100, [a], Victim: friend, Extra: 3, ExtraAlliance: 3, ExtraShip: Bomber));
        }

        var hints = FleetOf(s.At(14), a).AlliedHints;
        Assert.True(hints.Count == 0, string.Join("; ", hints));
    }

    [Fact]
    public void ACrewThatLeaves_SplitsAfterAboutTwentyMinutes()
    {
        var s = new Scenario();
        var (a, b) = (s.Add("g:1", 1, 11, 8), s.Add("g:2", 1, 12, 5));
        for (var i = 0; i < 5; i++) s.Mails.Add(new Mail(i + 1, i * 2, 100, [a, b]));
        // From minute 10, B fights on its own six jumps away while A stays.
        for (var i = 0; i < 15; i++)
        {
            s.Mails.Add(new Mail(i + 100, 10 + i * 2, 100, [a]));
            s.Mails.Add(new Mail(i + 200, 11 + i * 2, 106, [b]));
        }

        double? splitAt = null;
        for (var minute = 0.5; minute <= 40; minute += 1)
        {
            var together = FleetOf(s.At(minute), a).UnitKeys.Contains(b.Key);
            if (minute is >= 2 and <= 15) Assert.True(together, $"split too early, at minute {minute}");
            if (!together && minute > 2) splitAt ??= minute;
        }

        Assert.NotNull(splitAt);
        Assert.InRange(splitAt!.Value - 10, 12, 25);
    }

    [Fact]
    public void AScoreBouncingBetweenPossibleAndMerge_DoesNotFlip()
    {
        FleetPairState? state = null;
        var t = T0;
        double[] scores = [0.45, 0.65, 0.45, 0.62, 0.45, 0.64, 0.45, 0.40, 0.55];
        var statuses = new List<FleetLinkStatus>();
        foreach (var score in scores)
        {
            state = FleetLinker.Step(state, score, hardEvidence: true, vetoedNow: false, newVetoUtc: null, t);
            statuses.Add(state.Status);
            t = t.AddMinutes(2);
        }

        Assert.Equal(FleetLinkStatus.Possible, statuses[0]);
        Assert.All(statuses.Skip(1), s => Assert.Equal(FleetLinkStatus.Merged, s));

        // A pair that bounces below the merge line never merges.
        FleetPairState? other = null;
        foreach (var score in new[] { 0.45, 0.58, 0.45, 0.59, 0.50 })
        {
            other = FleetLinker.Step(other, score, true, false, null, t);
            Assert.Equal(FleetLinkStatus.Possible, other.Status);
        }

        // Merged, it splits only after 20 minutes under 0.35.
        var low = t;
        state = FleetLinker.Step(state, 0.30, true, false, null, low);
        Assert.Equal(FleetLinkStatus.Merged, FleetLinker.Step(state, 0.30, true, false, null, low.AddMinutes(19)).Status);
        state = FleetLinker.Step(state, 0.30, true, false, null, low.AddMinutes(19));
        Assert.Equal(FleetLinkStatus.Separate, FleetLinker.Step(state, 0.30, true, false, null, low.AddMinutes(20)).Status);
    }

    [Fact]
    public void FleetKey_StaysStableWhenACrewJoins()
    {
        var s = new Scenario();
        var a = s.Add("g:1", 1, 11, 6, firstSeenMinute: 10);
        var b = s.Add("g:2", 1, 12, 5, firstSeenMinute: 12);
        // C was first seen before both, and joins later.
        var c = s.Add("g:3", 1, 13, 5, firstSeenMinute: -30);
        for (var i = 0; i < 4; i++) s.Mails.Add(new Mail(i + 1, i * 2, 100, [a, b]));
        for (var i = 4; i < 8; i++) s.Mails.Add(new Mail(i + 1, i * 2, 100, [a, b, c]));

        var before = FleetOf(s.At(6.5), a);
        Assert.Equal("f:g:1", before.Key);
        Assert.Equal(2, before.UnitKeys.Count);

        for (var minute = 7.5; minute < 14; minute++) s.At(minute);
        var after = FleetOf(s.At(14.5), a);
        Assert.Equal(before.Key, after.Key);
        Assert.Equal(3, after.UnitKeys.Count);
        // C's merge time is when it joined; A and B count from when the fleet formed.
        Assert.Equal(T0.AddMinutes(8.5), after.JoinedUtc[c.Key]);
        Assert.Equal(before.JoinedUtc[a.Key], after.JoinedUtc[a.Key]);
    }

    [Fact]
    public void FriendlyFire_OnAnEnemyKillOfTheirOwn_CreatesNoLinkVetoOrHint()
    {
        var s = new Scenario();
        // A1 and A2: one alliance, fighting together. B: another alliance, killing A2's pilots while two of A1 end up on
        // each of those mails by accident.
        var (a1, a2, b) = (s.Add("g:1", 1, 11, 6), s.Add("g:2", 1, 12, 6), s.Add("g:3", 2, 21, 6));
        s.Mails.Add(new Mail(1, 0, 100, [a1, a2]));
        s.Mails.Add(new Mail(2, 2, 100, [a1, a2]));
        var minute = 4;
        for (var i = 0; i < 4; i++, minute += 3)
            s.Mails.Add(new Mail(10 + i, minute, 100, [b], Victim: a2) { Partial = (a1, 2), VictimIndex = i });

        var result = s.At(minute);

        Assert.Equal(FleetOf(result, a1).Key, FleetOf(result, a2).Key);
        Assert.NotEqual(FleetOf(result, a1).Key, FleetOf(result, b).Key);
        // B killing A2's pilots is a real veto; A1's stray hits on those mails are not.
        Assert.DoesNotContain(result.Pairs, p => p.Veto is not null && new FleetPairKey(p.A, p.B) == new FleetPairKey(a1.Key, a2.Key));
        Assert.Empty(FleetOf(result, b).AlliedHints);
        Assert.Empty(FleetOf(result, a1).AlliedHints);
        Assert.DoesNotContain(result.Pairs, p => (p.A == b.Key || p.B == b.Key) && p.Reasons.Any(r => r.Contains("shared killmail")));
    }
}
