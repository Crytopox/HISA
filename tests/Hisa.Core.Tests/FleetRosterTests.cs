using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class FleetRosterTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 20, 0, 0, DateTimeKind.Utc);
    private const long Alliance = 99;
    private const long ThirdParty = 77;

    private static KillmailParticipant Attacker(long km, long id, DateTime at, long alliance = Alliance, int? ship = 11963) =>
        new(km, id, $"P{id}", 1000, alliance, ship, false, 30000142, at);

    private static KillmailParticipant Victim(long km, long id, DateTime at, int? ship = 11963) =>
        new(km, id, $"P{id}", 1000, Alliance, ship, true, 30000142, at);

    private static IEnumerable<KillmailParticipant> Mail(long km, DateTime at, IEnumerable<long> ids) => ids.Select(id => Attacker(km, id, at));

    [Fact]
    public void SecondKill_ShowsKnownAndNewPilots_AndIgnoresThirdParties()
    {
        var first = Mail(1, Now.AddMinutes(-30), Enumerable.Range(1, 25).Select(i => (long)i));
        var second = Mail(2, Now.AddMinutes(-10), Enumerable.Range(1, 30).Select(i => (long)i))
            .Append(Attacker(2, 500, Now.AddMinutes(-10), ThirdParty));

        var roster = FleetRoster.Build([.. first, .. second], [1, 2], null, Now)!;

        Assert.Equal(30, roster.Known);
        Assert.Equal(30, roster.LastMailTotal);
        Assert.Equal(25, roster.LastMailKnown);
        Assert.Equal(5, roster.LastMailNew);
        Assert.DoesNotContain(roster.Members, m => m.CharacterId == 500);
        Assert.Equal(30, roster.StrengthNow);
    }

    [Fact]
    public void DeathRemovesThePilot_UntilSeenAgainAfterTheRefitCooldown()
    {
        var fleet = Mail(1, Now.AddMinutes(-40), [1, 2, 3, 4]).ToList();
        var died = Now.AddMinutes(-30);
        var death = Victim(2, 4, died);
        // Their damage still lands on a mail stamped two minutes after they died: not a return.
        var lateMail = Mail(3, died.AddMinutes(2), [1, 2, 4]);

        var lost = FleetRoster.Build([.. fleet, death, .. lateMail], [1, 2], null, Now)!;
        Assert.Equal(3, lost.StrengthNow);
        Assert.Equal(1, lost.Lost);
        Assert.Equal(RosterStatus.Lost, lost.Members.Single(m => m.CharacterId == 4).Status);

        var back = FleetRoster.Build([.. fleet, death, .. lateMail, .. Mail(4, died.AddMinutes(6), [1, 4])], [1, 2], null, Now)!;
        Assert.Equal(4, back.StrengthNow);
        Assert.Equal(0, back.Lost);
    }

    [Fact]
    public void ShipAndPodLossesAreBothCounted()
    {
        var fleet = Mail(1, Now.AddMinutes(-40), [1, 2, 3, 4]).ToList();
        var roster = FleetRoster.Build([.. fleet, Victim(2, 3, Now.AddMinutes(-20)), Victim(3, 4, Now.AddMinutes(-19), ship: 670)],
            [1, 2], null, Now)!;

        Assert.Equal(2, roster.Lost);
        Assert.Equal(1, roster.LostShips);
        Assert.Equal(1, roster.LostPods);
    }

    [Fact]
    public void IntelSightingAfterTheCooldown_BringsALostPilotBack()
    {
        var died = Now.AddMinutes(-30);
        var participants = Mail(1, Now.AddMinutes(-40), [1, 2, 3]).Append(Victim(2, 3, died)).ToList();

        var roster = FleetRoster.Build(participants, [1, 2, 3], new Dictionary<long, DateTime> { [3] = died.AddMinutes(10) }, Now)!;

        Assert.Equal(0, roster.Lost);
        Assert.Equal(3, roster.StrengthNow);
    }

    [Fact]
    public void NoKillmailsForTheGroup_HasNoRoster() =>
        Assert.Null(FleetRoster.Build([Attacker(1, 900, Now)], [1, 2], null, Now));

    [Fact]
    public void FriendlyFire_OnAnEnemyKillOfTheirOwn_IsNoKillOfTheirs()
    {
        var fleet = Mail(1, Now.AddMinutes(-40), [1, 2, 3, 4]).ToList();
        // Another alliance kills pilot 4; pilot 2 lands a stray hit on the same mail.
        var enemyKill = new[] { Attacker(2, 500, Now.AddMinutes(-30), ThirdParty), Attacker(2, 501, Now.AddMinutes(-30), ThirdParty),
            Attacker(2, 2, Now.AddMinutes(-30)), Victim(2, 4, Now.AddMinutes(-30)) };

        var roster = FleetRoster.Build([.. fleet, .. enemyKill], [1, 2], null, Now)!;

        Assert.Equal(new long[] { 1 }, roster.KillmailIds);
        Assert.Equal(new long[] { 2 }, roster.LossKillmailIds);
        Assert.Equal(RosterStatus.Lost, roster.Members.Single(m => m.CharacterId == 4).Status);
    }

    [Fact]
    public void KillsAndLosses_AreCountedOncePerKillmail()
    {
        // Two crews' pilots on the same mails (one merged fleet); pilot 4 dies, reships and dies again.
        var fleet = Mail(1, Now.AddMinutes(-40), [1, 2, 3, 4]).Concat(Mail(2, Now.AddMinutes(-35), [1, 2, 3, 4, 5, 6])).ToList();
        var deaths = new[] { Victim(3, 4, Now.AddMinutes(-30)), Victim(4, 4, Now.AddMinutes(-20)) };
        var back = Mail(5, Now.AddMinutes(-25), [1, 4, 5]);

        var roster = FleetRoster.Build([.. fleet, deaths[0], .. back, deaths[1], .. fleet], [1, 5], null, Now)!;

        Assert.Equal(new long[] { 1, 2, 5 }, roster.KillmailIds.Order());
        Assert.Equal(3, roster.KillmailCount);
        Assert.Equal(new long[] { 3, 4 }, roster.LossKillmailIds.Order());
        Assert.Equal(6, roster.Known);
    }
}

public sealed class LiveEvidenceTests
{
    private static readonly DateTime Now = new(2026, 12, 6, 20, 0, 0, DateTimeKind.Utc);
    private const int Sin = 22456, Rapier = 11963, Hulk = 22544, Catalyst = 16236;

    private static int? GroupOf(int type) => type switch
    {
        Sin => EveShipGroups.BlackOps,
        Rapier => EveShipGroups.ForceRecon,
        Hulk => EveShipGroups.Exhumer,
        Catalyst => EveShipGroups.Destroyer,
        _ => null
    };

    private static KillmailParticipant P(long km, long id, int ship, bool victim = false, double daysAgo = 1) =>
        new(km, id, null, 1, 1, ship, victim, 1, Now.AddDays(-daysAgo));

    [Fact]
    public void FlyingBlackOps_TagsBlackOps()
    {
        var (archetypes, reasons) = LiveEvidence.For(7, [P(1, 7, Sin), P(1, 8, Catalyst, victim: true)], GroupOf, Now);

        Assert.True(archetypes.HasFlag(ThreatArchetype.BlackOps));
        Assert.Contains(reasons, r => r.Contains("seen live", StringComparison.Ordinal));
    }

    [Fact]
    public void ReconOnAMailWithBlackOps_IsACyno()
    {
        var (archetypes, _) = LiveEvidence.For(7, [P(1, 7, Rapier), P(1, 9, Sin), P(1, 8, Catalyst, victim: true)], GroupOf, Now);

        Assert.True(archetypes.HasFlag(ThreatArchetype.CynoAlt));
    }

    [Fact]
    public void KillingMiners_TagsMiningHunter_AndOldMailsDoNotCount()
    {
        var mails = new[] { P(1, 7, Catalyst), P(1, 20, Hulk, true), P(2, 7, Catalyst), P(2, 21, Hulk, true) };
        var old = mails.Select(p => p with { TimestampUtc = Now.AddDays(-20) }).ToList();

        Assert.True(LiveEvidence.For(7, mails, GroupOf, Now).Archetypes.HasFlag(ThreatArchetype.MiningHunter));
        Assert.Equal(ThreatArchetype.None, LiveEvidence.For(7, old, GroupOf, Now).Archetypes);
    }
}
