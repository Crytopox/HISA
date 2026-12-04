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

    private static KillmailSummary Kill(int pilotShip, int attackers, params int[] otherGroups) => new()
    {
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

    private static ThreatScoreResult Score(ZkillCharacterStats? stats, ThreatArchetype archetypes, int localSightings = 0, bool deep = false) =>
        ThreatScoreCalculator.Compute(new ThreatScoreInput(stats, new ThreatClassification { Archetypes = archetypes }, deep, deep ? 30 : 0, localSightings, Now));

    [Fact]
    public void NoKillboardHistory_IsLowWithLowConfidence()
    {
        var result = Score(new ZkillCharacterStats(), ThreatArchetype.None);

        Assert.Equal(ThreatLevel.Low, result.Level);
        Assert.True(result.Confidence < 0.3);
        Assert.Contains("No killboard history", result.Reasons);
    }

    [Fact]
    public void ActiveHotDropper_ScoresCritical()
    {
        var stats = new ZkillCharacterStats { ShipsDestroyed = 2000, ShipsLost = 100, DangerRatio = 95, ActivePvpKills = 15, KillsLast90Days = 120 };

        var result = Score(stats, ThreatArchetype.HotDropper | ThreatArchetype.BlackOps, localSightings: 3, deep: true);

        Assert.Equal(ThreatLevel.Critical, result.Level);
        Assert.True(result.Score >= 75);
        Assert.True(result.Confidence >= 0.9);
        Assert.Contains(result.Reasons, r => r.Contains("Hot dropper", StringComparison.Ordinal));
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
