using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Core.Tests;

public sealed class ThreatClassifierTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    private static readonly Dictionary<long, int> Groups = new()
    {
        [22456] = EveShipGroups.BlackOps, // Sin
        [11963] = EveShipGroups.ForceRecon, // Rapier
        [12034] = EveShipGroups.StealthBomber, // Hound
        [11172] = EveShipGroups.CovertOps, // Helios
        [19720] = EveShipGroups.Dreadnought, // Revelation
        [11198] = EveShipGroups.Interceptor, // Stiletto
        [12011] = EveShipGroups.HeavyAssaultCruiser, // Vagabond
        [16236] = EveShipGroups.Destroyer // Catalyst
    };

    private static int? GroupOf(long typeId) => Groups.TryGetValue(typeId, out var g) ? g : null;

    private static KillmailSummary Kill(int pilotShip, int attackers, params int[] otherGroups) => KillOf(pilotShip, attackers, null, otherGroups);

    private static KillmailSummary KillOf(int pilotShip, int attackers, int? victimGroup, params int[] otherGroups) => new()
    {
        VictimShipGroupId = victimGroup,
        KillmailId = Random.Shared.NextInt64(1, long.MaxValue),
        TimeUtc = Now.AddDays(-1),
        PilotShipTypeId = pilotShip,
        PilotShipGroupId = GroupOf(pilotShip),
        AttackerCount = attackers,
        AttackerShipGroupIds = otherGroups,
        BlackOpsAttackers = otherGroups.Count(g => g == EveShipGroups.BlackOps),
        CapitalAttackers = otherGroups.Count(EveShipGroups.Capitals.Contains)
    };

    private static readonly ZkillCharacterStats ActiveStats =
        new() { ShipsDestroyed = 200, ShipsLost = 20, DangerRatio = 80, ActivePvpKills = 8, KillsLast90Days = 40 };

    [Fact]
    public void FleetPilotInHacs_WithCapitalsAndAMarshalOnTheMails_IsNotAHotDropper()
    {
        // The reported case: a HAC pilot whose fleet brings a FAX, and a Marshal brawling on some mails.
        var withFax = Enumerable.Range(0, 6).Select(_ => Kill(12011, 25, EveShipGroups.ForceAuxiliary, EveShipGroups.HeavyAssaultCruiser)).ToList();
        var withMarshal = Enumerable.Range(0, 3).Select(_ => Kill(12011, 25, EveShipGroups.HeavyAssaultCruiser)).ToList();
        var other = Kill(12011, 25, EveShipGroups.HeavyAssaultCruiser);
        // A Marshal is in the Black Ops group but never counts as a drop.
        var marshalMails = withMarshal.Select(k => new KillmailSummary
        {
            KillmailId = k.KillmailId, TimeUtc = k.TimeUtc, PilotShipTypeId = k.PilotShipTypeId, PilotShipGroupId = k.PilotShipGroupId,
            AttackerCount = 25, AttackerShipGroupIds = [EveShipGroups.BlackOps], BlackOpsAttackers = 0
        });

        var result = ThreatClassifier.Classify(ActiveStats, [], [.. withFax, .. marshalMails, other], null, GroupOf, Now);

        Assert.False(result.Archetypes.HasFlag(ThreatArchetype.HotDropper));
        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.CapitalSupport));
        Assert.Empty(ThreatClassifier.Visible(result.Archetypes & ThreatArchetype.CapitalSupport));
    }

    [Fact]
    public void RidingWithBlackOpsInANormalHull_IsNotADropper_ButIsNoted()
    {
        var kills = Enumerable.Range(0, 5).Select(_ => Kill(12011, 10, EveShipGroups.BlackOps, EveShipGroups.BlackOps)).ToList();

        var result = ThreatClassifier.Classify(ActiveStats, [], kills, null, GroupOf, Now);

        Assert.False(result.Archetypes.HasFlag(ThreatArchetype.HotDropper));
        Assert.Contains(result.Signals, s => s.Contains("alongside Black Ops, but not in a drop hull"));
    }

    [Fact]
    public void DropHullsOnBlackOpsMails_AreAHotDropper_WithStrengthFromTheCount()
    {
        var thin = Enumerable.Range(0, 3).Select(_ => Kill(11963, 8, EveShipGroups.BlackOps))
            .Concat(Enumerable.Range(0, 7).Select(_ => Kill(12011, 8))).ToList();
        var clear = Enumerable.Range(0, 8).Select(_ => Kill(11963, 8, EveShipGroups.BlackOps)).ToList();

        var thinResult = ThreatClassifier.Classify(ActiveStats, [], thin, null, GroupOf, Now);
        var clearResult = ThreatClassifier.Classify(ActiveStats, [], clear, null, GroupOf, Now);

        Assert.True(thinResult.Archetypes.HasFlag(ThreatArchetype.HotDropper));
        Assert.Equal(0.6, thinResult.Strength[ThreatArchetype.HotDropper], 2);
        Assert.Equal(1.0, clearResult.Strength[ThreatArchetype.HotDropper], 2);
        Assert.Contains(clearResult.Signals, s => s.StartsWith("Hot dropper: 8 of 8 kills") && s.Contains("Force Recon"));

        static int Capability(ThreatClassification c) => ThreatScoreCalculator.Compute(new ThreatScoreInput(
            ActiveStats, c, true, 10, [], Now, Now.AddDays(-1))).Score;
        Assert.True(Capability(thinResult) < Capability(clearResult));
    }

    [Fact]
    public void CapitalsOnTheMails_OnlyMakeAHotDropper_WithACynoFitLoss()
    {
        var kills = Enumerable.Range(0, 5).Select(_ => Kill(11963, 6, EveShipGroups.Dreadnought)).ToList();
        var cynoLoss = new KillmailSummary { KillmailId = 2, TimeUtc = Now.AddDays(-2), IsLoss = true, PilotShipTypeId = 11963, PilotShipGroupId = EveShipGroups.ForceRecon, VictimFitCyno = true };
        var structureKills = Enumerable.Range(0, 5).Select(_ => Kill(12011, 30, EveShipGroups.Dreadnought) is var k
            ? new KillmailSummary { KillmailId = k.KillmailId, TimeUtc = k.TimeUtc, PilotShipTypeId = k.PilotShipTypeId, PilotShipGroupId = k.PilotShipGroupId,
                AttackerCount = 30, CapitalAttackers = 1, VictimIsStructure = true }
            : null!).ToList();

        Assert.False(ThreatClassifier.Classify(ActiveStats, [], kills, null, GroupOf, Now).Archetypes.HasFlag(ThreatArchetype.HotDropper));
        Assert.True(ThreatClassifier.Classify(ActiveStats, [], [.. kills, cynoLoss], null, GroupOf, Now).Archetypes.HasFlag(ThreatArchetype.HotDropper));
        // Capitals shooting a structure aren't a drop on anyone.
        Assert.Equal(ThreatArchetype.None, ThreatClassifier.Classify(ActiveStats, [], structureKills, null, GroupOf, Now).Archetypes
            & (ThreatArchetype.HotDropper | ThreatArchetype.CapitalSupport));
    }

    [Fact]
    public void SecondTag_AddsAboutAThirdOfItsWeight()
    {
        var one = new ThreatClassification { Archetypes = ThreatArchetype.HotDropper };
        var two = new ThreatClassification { Archetypes = ThreatArchetype.HotDropper | ThreatArchetype.Hunter };
        int Capability(ThreatClassification c) => ThreatScoreCalculator.Compute(new ThreatScoreInput(ActiveStats, c, true, 10, [], Now, Now.AddDays(-1))).Score;

        Assert.Equal(4, Capability(two) - Capability(one)); // 10 × 0.35 ≈ 4
    }

    [Fact]
    public void CovertCynoLossWithBlopsKills_IsHotDropper()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 200, ShipsLost = 20, DangerRatio = 90, ActivePvpKills = 8, KillsLast90Days = 40 };
        var kills = Enumerable.Range(0, 6).Select(_ => Kill(11963, 8, EveShipGroups.BlackOps, EveShipGroups.BlackOps)).ToList();
        var loss = new KillmailSummary { KillmailId = 1, TimeUtc = Now.AddDays(-2), IsLoss = true, PilotShipTypeId = 11963, PilotShipGroupId = EveShipGroups.ForceRecon, VictimFitCyno = true, VictimFitCovertCyno = true };

        var result = ThreatClassifier.Classify(stats, [], [.. kills, loss], null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.HotDropper));
        Assert.True(result.CovertCynoFitSeen);
        Assert.True(result.BlackOpsDropShare >= 0.99);
    }

    [Fact]
    public void MostlyKillsMiningHulls_IsMiningHunter()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 80, ActivePvpKills = 6, KillsLast90Days = 20 };
        var mining = Enumerable.Range(0, 4).Select(_ => KillOf(16236, 2, EveShipGroups.Exhumer)).ToList();
        var other = Enumerable.Range(0, 4).Select(_ => KillOf(16236, 2, EveShipGroups.Destroyer)).ToList();

        var hunter = ThreatClassifier.Classify(stats, [], [.. mining, .. other], null, GroupOf, Now);
        var notHunter = ThreatClassifier.Classify(stats, [], [mining[0], .. other], null, GroupOf, Now);

        Assert.True(hunter.Archetypes.HasFlag(ThreatArchetype.MiningHunter));
        Assert.False(notHunter.Archetypes.HasFlag(ThreatArchetype.MiningHunter));
    }

    [Fact]
    public void FliesBlackOpsHulls_IsBlackOps()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 50, ActivePvpKills = 3, KillsLast90Days = 10 };
        var kills = Enumerable.Range(0, 4).Select(_ => Kill(22456, 6, EveShipGroups.BlackOps)).ToList();

        var result = ThreatClassifier.Classify(stats, [], kills, null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.BlackOps));
    }

    [Fact]
    public void ExplorationFitLosses_AreExplorerNotHotDropper()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 1, ShipsLost = 6, DangerRatio = 5 };
        var losses = Enumerable.Range(0, 3).Select(i => new KillmailSummary
        {
            KillmailId = i + 1, TimeUtc = Now.AddDays(-3), IsLoss = true, PilotShipTypeId = 11172, PilotShipGroupId = EveShipGroups.CovertOps, VictimFitExploration = true
        }).ToList();

        var result = ThreatClassifier.Classify(stats, [], losses, null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.Explorer));
        Assert.False(result.Archetypes.HasFlag(ThreatArchetype.HotDropper));
        Assert.False(result.Archetypes.HasFlag(ThreatArchetype.Hunter));
    }

    [Fact]
    public void HighSoloRatio_IsSolo()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 100, SoloKills = 60, ActivePvpKills = 5, KillsLast90Days = 20 };

        var result = ThreatClassifier.Classify(stats, [], [], null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.Solo));
    }

    [Fact]
    public void LargeAttackerCountsFromLabels_IsLargeFleet()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 300, SoloKills = 0, ActivePvpKills = 10, KillsLast90Days = 50 };
        var refs = Enumerable.Range(0, 10).Select(i => new ZkillKillmailRef
        {
            KillmailId = i + 1, Hash = "h", Labels = ["#:2+", "#:5+", "#:10+", "#:25+", "#:50+", "pvp"]
        }).ToList();

        var result = ThreatClassifier.Classify(stats, refs, [], null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.LargeFleet));
        Assert.Equal(50, result.MedianGangSize);
    }

    [Fact]
    public void SmallGangInFastHulls_IsNanoGang()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 80, SoloKills = 5, ActivePvpKills = 6, KillsLast90Days = 30 };
        var kills = Enumerable.Range(0, 8).Select(i => Kill(i % 2 == 0 ? 11198 : 12011, 4)).ToList();

        var result = ThreatClassifier.Classify(stats, [], kills, null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.SmallGang));
        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.NanoGang));
    }

    [Fact]
    public void YoungCharacterWithCynoLoss_IsCynoAlt()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 0, ShipsLost = 3 };
        var character = new CharacterPublicInfo { BirthdayUtc = Now.AddDays(-12), CorporationId = 1000166 };
        var loss = new KillmailSummary { KillmailId = 5, TimeUtc = Now.AddDays(-4), IsLoss = true, VictimFitCyno = true };

        var result = ThreatClassifier.Classify(stats, [], [loss], character, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.CynoAlt));
        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.NewCharacter));
    }

    [Fact]
    public void NoRecentKills_IsInactive()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 500, ActivePvpKills = 0, KillsLast90Days = 0 };

        var result = ThreatClassifier.Classify(stats, [], [], null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.Inactive));
    }

    [Fact]
    public void OldKillmails_AreIgnoredWhenTwoWeeksHaveEnough()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 300, ActivePvpKills = 6, KillsLast90Days = 40 };
        var recent = Enumerable.Range(0, 6).Select(_ => Kill(12011, 5)).ToList();
        var oldDrops = Enumerable.Range(0, 6).Select(_ => Kill(22456, 30, EveShipGroups.BlackOps)).Select(k => WithTime(k, Now.AddDays(-20))).ToList();

        var result = ThreatClassifier.Classify(stats, [], [.. recent, .. oldDrops], null, GroupOf, Now);

        Assert.False(result.Archetypes.HasFlag(ThreatArchetype.BlackOps));
        Assert.Equal(ThreatClassifier.EvidenceDays, result.EvidenceWindowDays);
        Assert.Equal(6, result.EvidenceKillmails);
    }

    [Fact]
    public void FewRecentKillmails_WidenToThirtyDays_ButNeverOlder()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 300, ActivePvpKills = 1, KillsLast90Days = 10 };
        var drops = Enumerable.Range(0, 4).Select(_ => Kill(22456, 10, EveShipGroups.BlackOps)).Select(k => WithTime(k, Now.AddDays(-20))).ToList();
        var ancient = Enumerable.Range(0, 4).Select(_ => Kill(19720, 50)).Select(k => WithTime(k, Now.AddDays(-60))).ToList();

        var result = ThreatClassifier.Classify(stats, [], [.. drops, .. ancient], null, GroupOf, Now);

        Assert.True(result.Archetypes.HasFlag(ThreatArchetype.BlackOps));
        Assert.Equal(ThreatClassifier.WideEvidenceDays, result.EvidenceWindowDays);
        Assert.Equal(4, result.EvidenceKillmails);
    }

    [Fact]
    public void ZkillTopShipsAlone_DoNotTagBlackOpsOrHunter()
    {
        var stats = new ZkillCharacterStats
        {
            ShipsDestroyed = 400, ActivePvpKills = 4, KillsLast90Days = 30,
            TopShips = [new ZkillTopEntry(22456, "Sin", 200), new ZkillTopEntry(12034, "Hound", 150)]
        };

        var result = ThreatClassifier.Classify(stats, [], [], null, GroupOf, Now);

        Assert.False(result.Archetypes.HasFlag(ThreatArchetype.BlackOps));
        Assert.False(result.Archetypes.HasFlag(ThreatArchetype.Hunter));
    }

    [Fact]
    public void Visible_HidesGangSizesAndKillboardCapitals()
    {
        var all = ThreatArchetype.Solo | ThreatArchetype.SmallGang | ThreatArchetype.NanoGang | ThreatArchetype.MediumGang
                  | ThreatArchetype.LargeFleet | ThreatArchetype.Capital | ThreatArchetype.HotDropper | ThreatArchetype.Explorer;

        Assert.Equal([ThreatArchetype.HotDropper, ThreatArchetype.Explorer], ThreatClassifier.Visible(all));
    }

    private static KillmailSummary WithTime(KillmailSummary k, DateTime time) => new()
    {
        KillmailId = k.KillmailId, TimeUtc = time, PilotShipTypeId = k.PilotShipTypeId, PilotShipGroupId = k.PilotShipGroupId,
        AttackerCount = k.AttackerCount, AttackerShipGroupIds = k.AttackerShipGroupIds, VictimShipGroupId = k.VictimShipGroupId
    };

    [Theory]
    [InlineData(new[] { "#:1", "solo" }, 1)]
    [InlineData(new[] { "#:2+", "#:5+" }, 5)]
    [InlineData(new[] { "pvp" }, null)]
    public void GangSizeFromLabels_TakesLargestBucket(string[] labels, int? expected) =>
        Assert.Equal(expected, ThreatClassifier.GangSizeFromLabels(labels));
}

public sealed class ThreatScoreCalculatorTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);

    private static ThreatScoreResult Score(ZkillCharacterStats? stats, ThreatArchetype archetypes, bool deep = false,
        IReadOnlyList<DateTime>? killTimes = null) =>
        ThreatScoreCalculator.Compute(new ThreatScoreInput(stats, new ThreatClassification { Archetypes = archetypes }, deep, deep ? 30 : 0,
            killTimes ?? [], Now));

    [Fact]
    public void NoKillboardHistory_IsLowWithLowConfidence()
    {
        var result = Score(new ZkillCharacterStats(), ThreatArchetype.None);

        Assert.Equal(ThreatLevel.Low, result.Level);
        Assert.True(result.Confidence < 0.3);
        Assert.Contains("No killboard history", result.Reasons);
    }

    [Fact]
    public void ActiveHotDropper_CapabilityIsHighButNeverCriticalOnItsOwn()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 2000, ShipsLost = 100, DangerRatio = 95, ActivePvpKills = 15, KillsLast90Days = 120 };

        var result = Score(stats, ThreatArchetype.HotDropper | ThreatArchetype.BlackOps, deep: true, killTimes: [Now.AddHours(-1)]);

        Assert.InRange(result.Score, 28, ThreatScoreCalculator.CapabilityMax);
        Assert.True(result.Confidence >= 0.9);
        Assert.Contains(result.Reasons, r => r.Contains("Hot dropper", StringComparison.Ordinal));
        Assert.Contains(result.Reasons, r => r.Contains("last 3h", StringComparison.Ordinal));
    }

    [Fact]
    public void StaleKillboard_HalvesArchetypeWeight()
    {
        var active = new ZkillCharacterStats { ShipsDestroyed = 500, ActivePvpKills = 3, KillsLast90Days = 20 };
        var quiet = new ZkillCharacterStats { ShipsDestroyed = 500, ActivePvpKills = 0, KillsLast90Days = 0 };

        var fresh = Score(active, ThreatArchetype.HotDropper, deep: true);
        var old = ThreatScoreCalculator.Compute(new ThreatScoreInput(quiet, new ThreatClassification { Archetypes = ThreatArchetype.HotDropper },
            true, 30, [], Now, Now.AddDays(-45)));
        var capitals = Score(active, ThreatArchetype.Capital, deep: true);

        Assert.Contains(fresh.Reasons, r => r.StartsWith("+16 Hot dropper", StringComparison.Ordinal));
        Assert.Contains(old.Reasons, r => r.StartsWith("+8 Hot dropper profile (last kill 45d ago)", StringComparison.Ordinal));
        // Killboard capitals alone add nothing: only a capital seen right now counts.
        Assert.DoesNotContain(capitals.Reasons, r => r.Contains("Capitals", StringComparison.Ordinal) && r.StartsWith('+'));
    }

    [Fact]
    public void Explorer_IsCappedLow()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 5000, ShipsLost = 10, DangerRatio = 50, ActivePvpKills = 10, KillsLast90Days = 10 };

        var result = Score(stats, ThreatArchetype.Explorer);

        Assert.True(result.Score <= 25);
    }

    [Fact]
    public void Inactive_IsDampened()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 1000, DangerRatio = 90 };

        var active = Score(stats, ThreatArchetype.Solo);
        var inactive = Score(stats, ThreatArchetype.Solo | ThreatArchetype.Inactive);

        Assert.True(inactive.Score < active.Score);
    }

    [Fact]
    public void IsActiveNow_RequiresAboveAverageHour()
    {
        var hours = new int[24];
        hours[20] = 30;
        hours[21] = 10;
        Assert.True(ThreatScoreCalculator.IsActiveNow(hours, 20));
        Assert.False(ThreatScoreCalculator.IsActiveNow(hours, 8));
        Assert.False(ThreatScoreCalculator.IsActiveNow(new int[24], 20));
    }
}

public sealed class ThreatSituationTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
    private const ThreatArchetype Dropper = ThreatArchetype.HotDropper | ThreatArchetype.BlackOps;

    private static ThreatScoreResult Apply(int capability, ThreatArchetype archetypes, ThreatSituation situation,
        IReadOnlyList<DateTime>? killTimes = null, double confidence = 0.9) =>
        ThreatScoreCalculator.ApplySituation(new ThreatScoreResult(capability, confidence, ThreatScoreCalculator.LevelFor(capability), []),
            archetypes, killTimes ?? [], situation, Now);

    [Fact]
    public void DropperAlone_IsHighButCapped()
    {
        var low = Apply(30, Dropper, new ThreatSituation());
        var high = Apply(60, Dropper, new ThreatSituation { IndependentReports = 2 });

        Assert.InRange(low.Score, 55, 70);
        Assert.InRange(high.Score, 55, 70);
        Assert.Equal(ThreatLevel.High, low.Level);
    }

    [Fact]
    public void DropperConfirmedInInterceptor_UsesSoloCap()
    {
        var result = Apply(60, Dropper, new ThreatSituation { IndependentReports = 2, ConfirmedShipGroupId = EveShipGroups.Interceptor });

        Assert.True(result.Score <= 55);
    }

    [Fact]
    public void CorroboratedDropperGroup_CanGoCritical()
    {
        var plain = Apply(40, Dropper, new ThreatSituation { ObservedGroupSize = 12, GroupCorroborated = true, SeenOnKillmail = true });
        var result = Apply(40, Dropper, new ThreatSituation { ObservedGroupSize = 12, GroupCorroborated = true, SeenOnKillmail = true, BigGunsSeen = true });

        Assert.True(plain.Score < 75, $"12 pilots without big guns or kills scored {plain.Score}");
        Assert.Equal(ThreatLevel.Critical, result.Level);
        Assert.True(result.Score < 90);
    }

    [Fact]
    public void LargeCapitalFleetWithRecentKills_Reaches90()
    {
        var situation = new ThreatSituation { ObservedGroupSize = 30, GroupCorroborated = true, SeenOnKillmail = true,
            BigGunsSeen = true, ObservedKillsLast3Hours = 2 };

        var withKills = Apply(40, ThreatArchetype.LargeFleet, situation, [Now.AddHours(-1)]);
        var noBigGuns = Apply(40, ThreatArchetype.LargeFleet, situation with { BigGunsSeen = false }, [Now.AddHours(-1)]);

        Assert.True(withKills.Score >= 90, $"scored {withKills.Score}");
        Assert.True(noBigGuns.Score < 90);
    }

    [Fact]
    public void UncorroboratedGroupReport_HalvesBonusAndStaysAt60OrBelow()
    {
        var result = Apply(50, ThreatArchetype.Hunter, new ThreatSituation { ObservedGroupSize = 10 });

        Assert.True(result.Score <= 60);
        Assert.Contains(result.Reasons, r => r.Contains("unconfirmed", StringComparison.Ordinal));
    }

    [Fact]
    public void SmallConfirmedGang_IsCappedBelowCritical()
    {
        var result = Apply(58, ThreatArchetype.Hunter, new ThreatSituation { ObservedGroupSize = 4, GroupCorroborated = true, SeenOnKillmail = true });

        Assert.True(result.Score <= 55);
    }

    [Fact]
    public void Watchlist_FloorsAtHigh()
    {
        var result = Apply(10, ThreatArchetype.None, new ThreatSituation { Watch = new ThreatWatchEntry { Name = "FC", Label = "FC" } });

        Assert.Equal(65, result.Score);
        Assert.Contains(result.Reasons, r => r.Contains("watchlist (FC)", StringComparison.Ordinal));
    }

    [Fact]
    public void OldBigFleetKillmail_DoesNotCountForALoneSightingNow()
    {
        var result = Apply(55, ThreatArchetype.Capital | ThreatArchetype.LargeFleet, new ThreatSituation
        {
            IndependentReports = 2, ObservedGroupSize = 1, HistoricGroupSize = 60, HistoricGroupHoursAgo = 7
        });

        Assert.True(result.Score <= 45);
        Assert.Contains(result.Reasons, r => r.Contains("flew with ~60 7h ago", StringComparison.Ordinal));
        Assert.Contains(result.Reasons, r => r.Contains("fleet pilot seen without a fleet", StringComparison.Ordinal));
    }

    [Fact]
    public void GroupBonus_FadesWithAge()
    {
        ThreatScoreResult At(double minutes) => Apply(30, ThreatArchetype.Hunter, new ThreatSituation
        {
            ObservedGroupSize = 10, GroupCorroborated = true, SeenOnKillmail = true,
            SizeFreshness = ThreatScoreCalculator.Freshness(TimeSpan.FromMinutes(minutes)), LastSeenMinutes = minutes
        });

        Assert.True(At(20).Score > At(90).Score);
        Assert.True(At(90).Score > At(130).Score);
        Assert.True(At(130).Score <= 45);
    }

    [Fact]
    public void NotSeenForAWhile_Decays_ButNotBelowSixtyPercentOfCapability()
    {
        var group = new ThreatSituation { ObservedGroupSize = 10, GroupCorroborated = true, SeenOnKillmail = true };
        var fresh = Apply(50, Dropper, group);
        var stale = Apply(50, Dropper, group with { LastSeenMinutes = 100, SizeFreshness = 0.5 });
        var lone = Apply(40, ThreatArchetype.Hunter, new ThreatSituation { IndependentReports = 2, LastSeenMinutes = 400 });

        Assert.True(stale.Score < fresh.Score);
        Assert.True(lone.Score >= 24);
        Assert.Contains(lone.Reasons, r => r.Contains("not seen for", StringComparison.Ordinal));
    }

    [Fact]
    public void SoloAndSmallGangCaps()
    {
        Assert.True(Apply(60, ThreatArchetype.Hunter, new ThreatSituation { IndependentReports = 2 }).Score <= 45);
        Assert.True(Apply(60, ThreatArchetype.Hunter, new ThreatSituation { ObservedGroupSize = 4 }).Score <= 50);
        Assert.InRange(Apply(60, ThreatArchetype.Hunter,
            new ThreatSituation { ObservedGroupSize = 4, GroupCorroborated = true, SeenOnKillmail = true }).Score, 51, 55);
    }

    [Fact]
    public void Camping_AddsBonus_ButSoloCamperStaysMedium()
    {
        var camp = new CampInfo(1, "Jita", Now.AddMinutes(-35), 4);
        var gang = new ThreatSituation { ObservedGroupSize = 8, GroupCorroborated = true, SeenOnKillmail = true };

        var passing = Apply(40, ThreatArchetype.Hunter, gang);
        var camping = Apply(40, ThreatArchetype.Hunter, gang with { Camp = camp });
        var solo = Apply(55, ThreatArchetype.Hunter, new ThreatSituation { IndependentReports = 3, Camp = camp });

        Assert.Equal(passing.Score + 10, camping.Score);
        Assert.Contains(camping.Reasons, r => r.Contains("camping Jita for 35m", StringComparison.Ordinal));
        Assert.True(solo.Score <= 45);
    }

    [Fact]
    public void DropperFlyingTackleInAGang_IsNotTreatedAsAHotDrop()
    {
        // Horned0w1-style: dropper killboard, but the latest killmail has them in an interceptor with ~6 allies.
        var result = Apply(32, Dropper, new ThreatSituation
        {
            ObservedGroupSize = 6, GroupCorroborated = true, SeenOnKillmail = true,
            ConfirmedShipGroupId = EveShipGroups.Interceptor, ConfirmedShipName = "Malediction"
        });

        Assert.True(result.Score < 60, $"scored {result.Score}");
        Assert.NotEqual(ThreatLevel.Critical, result.Level);
        Assert.Contains(result.Reasons, r => r.Contains("flying Malediction (tackle)", StringComparison.Ordinal));
        Assert.DoesNotContain(result.Reasons, r => r.Contains("dangerous profile", StringComparison.Ordinal));
    }

    [Fact]
    public void BigFleetWithoutBigGunsOrKills_StaysBelowCritical()
    {
        var result = Apply(40, ThreatArchetype.LargeFleet | ThreatArchetype.Hunter,
            new ThreatSituation { ObservedGroupSize = 25, GroupCorroborated = true, SeenOnKillmail = true });

        Assert.True(result.Score < 75, $"scored {result.Score}");
    }

    [Fact]
    public void DropperInAPod_IsCappedLow()
    {
        var result = Apply(60, Dropper, new ThreatSituation { IndependentReports = 2, ConfirmedShipGroupId = EveShipGroups.Capsule });

        Assert.True(result.Score <= 25);
    }

    [Fact]
    public void SeenAloneRepeatedly_LowersScore()
    {
        var baseline = Apply(45, ThreatArchetype.Hunter, new ThreatSituation { IndependentReports = 2 });
        var alone = Apply(45, ThreatArchetype.Hunter, new ThreatSituation { IndependentReports = 2, AloneSightings = 3 });

        Assert.True(alone.Score < baseline.Score);
    }
}

public sealed class CynoAltDetectorTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 20, 0, 0, DateTimeKind.Utc);
    private static readonly JumpGraph Graph = new([(1, 2), (2, 3), (3, 4), (4, 5), (5, 6)]);

    private static HostileSighting At(string name, long system, double minutesAgo) => new()
    {
        Name = name, SystemId = system, TimestampUtc = Now.AddMinutes(-minutesAgo), Source = HostileSightingSource.Intel, ReportKey = $"{name}{system}{minutesAgo}"
    };

    private static PilotThreatProfile Young(long id = 99, long corp = 2_000_500, long? alliance = null) => new()
    {
        CharacterId = id, Name = "Alt", CorporationId = corp, AllianceId = alliance, BirthdayUtc = Now.AddDays(-30), ShipsDestroyed = 2
    };

    private static HotDropAnchor Anchor(long system, double minutesAgo, long corp = 2_000_001, long alliance = 99_000_001) =>
        new("Droppers", 7, new HashSet<long> { 1001, 1002 }, new HashSet<long> { corp }, new HashSet<long> { alliance }, At("Dropper", system, minutesAgo));

    [Fact]
    public void CoSightedWithDropper_IsStrong()
    {
        var result = CynoAltDetector.Evaluate(Young(), At("Alt", 6, 5), new HashSet<long> { 1001 }, [Anchor(1, 10)], Graph, Now);

        Assert.Equal(CynoSuspicionStrength.Strong, result?.Strength);
    }

    [Fact]
    public void SameAllianceNearby_IsStrong()
    {
        var result = CynoAltDetector.Evaluate(Young(alliance: 99_000_001), At("Alt", 6, 5), new HashSet<long>(), [Anchor(1, 60)], Graph, Now);

        Assert.Equal(CynoSuspicionStrength.Strong, result?.Strength);
    }

    [Fact]
    public void CloseInSpaceAndTime_IsWeak()
    {
        var result = CynoAltDetector.Evaluate(Young(), At("Alt", 3, 5), new HashSet<long>(), [Anchor(1, 15)], Graph, Now);

        Assert.Equal(CynoSuspicionStrength.Weak, result?.Strength);
    }

    [Fact]
    public void FarAwayStaleOrVeteran_IsNotSuspect()
    {
        Assert.Null(CynoAltDetector.Evaluate(Young(), At("Alt", 6, 5), new HashSet<long>(), [Anchor(1, 15)], Graph, Now));
        Assert.Null(CynoAltDetector.Evaluate(Young(), At("Alt", 2, 5), new HashSet<long>(), [Anchor(1, 200)], Graph, Now));
        var veteran = Young() with { BirthdayUtc = Now.AddYears(-5), ShipsDestroyed = 900 };
        Assert.Null(CynoAltDetector.Evaluate(veteran, At("Alt", 2, 5), new HashSet<long> { 1001 }, [Anchor(1, 10)], Graph, Now));
    }
}

public sealed class KillmailRelevanceTests
{
    private static readonly Dictionary<int, int> Groups = new()
    {
        [1] = EveShipGroups.BlackOps, [2] = EveShipGroups.ForceRecon, [3] = EveShipGroups.Dreadnought, [4] = EveShipGroups.Cruiser
    };

    private static IntelKillmailAttacker A(int id, int ship, bool finalBlow = false, int damage = 0) =>
        new() { CharacterId = id, Name = $"P{id}", ShipTypeId = ship, FinalBlow = finalBlow, DamageDone = damage };

    private static int? GroupOf(int type) => Groups.TryGetValue(type, out var g) ? g : null;

    [Fact]
    public void PicksFinalBlowThenBigGunsThenCyno_UpToFour()
    {
        var attackers = new[] { A(10, 4, damage: 9000), A(11, 4, finalBlow: true), A(12, 1), A(13, 3), A(14, 2), A(15, 2), A(16, 4) };

        var picks = KillmailRelevance.Pick(attackers, GroupOf);

        Assert.Equal(new[] { (11, "final blow"), (12, "Black Ops"), (13, "capital"), (14, "likely cyno") },
            picks.Select(p => (p.Attacker.CharacterId!.Value, p.Role)).ToArray());
    }

    [Fact]
    public void ReconIsOnlyACynoWhenBlackOpsOrCapitalsArePresent()
    {
        var picks = KillmailRelevance.Pick([A(1, 4, finalBlow: true), A(2, 2), A(3, 4, damage: 500)], GroupOf);

        Assert.Equal(new[] { "final blow", "top damage" }, picks.Select(p => p.Role).ToArray());
    }

    [Fact]
    public void ExcludedPilotsAreSkipped()
    {
        var picks = KillmailRelevance.Pick([A(1, 4, finalBlow: true), A(2, 1)], GroupOf, new HashSet<long> { 1 });

        Assert.Equal(2, Assert.Single(picks).Attacker.CharacterId);
    }
}
