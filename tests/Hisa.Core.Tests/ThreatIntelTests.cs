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
        AttackerShipGroupIds = otherGroups
    };

    [Fact]
    public void CovertCynoLossWithBlopsKills_IsHotDropper()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 200, ShipsLost = 20, DangerRatio = 90, ActivePvpKills = 8, KillsLast90Days = 40 };
        var kills = Enumerable.Range(0, 6).Select(_ => Kill(11963, 8, EveShipGroups.BlackOps, EveShipGroups.BlackOps)).ToList();
        var loss = new KillmailSummary { KillmailId = 1, IsLoss = true, PilotShipTypeId = 11963, PilotShipGroupId = EveShipGroups.ForceRecon, VictimFitCyno = true, VictimFitCovertCyno = true };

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
            KillmailId = i + 1, IsLoss = true, PilotShipTypeId = 11172, PilotShipGroupId = EveShipGroups.CovertOps, VictimFitExploration = true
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
        var loss = new KillmailSummary { KillmailId = 5, IsLoss = true, VictimFitCyno = true };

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

        Assert.InRange(result.Score, 50, ThreatScoreCalculator.CapabilityMax);
        Assert.True(result.Confidence >= 0.9);
        Assert.Contains(result.Reasons, r => r.Contains("Hot dropper", StringComparison.Ordinal));
        Assert.Contains(result.Reasons, r => r.Contains("last 3h", StringComparison.Ordinal));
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
        var result = Apply(55, Dropper, new ThreatSituation { ObservedGroupSize = 10, GroupCorroborated = true, SeenOnKillmail = true });

        Assert.Equal(ThreatLevel.Critical, result.Level);
        Assert.True(result.Score < 90);
    }

    [Fact]
    public void LargeCapitalFleetWithRecentKills_Reaches90()
    {
        var situation = new ThreatSituation { ObservedGroupSize = 20, GroupCorroborated = true, SeenOnKillmail = true };

        var withKills = Apply(55, ThreatArchetype.Capital, situation, [Now.AddHours(-1)]);
        var stale = Apply(55, ThreatArchetype.Capital, situation, [Now.AddHours(-10)]);

        Assert.True(withKills.Score >= 90);
        Assert.True(stale.Score < 90);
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
