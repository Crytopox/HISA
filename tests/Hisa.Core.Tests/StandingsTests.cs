using Hisa.Core.Models;
using Hisa.Core.Standings;

namespace Hisa.Core.Tests;

public sealed class StandingsTests
{
    private static readonly CoalitionDataSet Data = new()
    {
        Updated = "2026-11-29",
        Coalitions =
        [
            new CoalitionDefinition
            {
                Id = "north", Name = "North", Color = "#D68BD9",
                Alliances = [new AllianceInfo { Id = 10, Name = "Ours" }, new AllianceInfo { Id = 11, Name = "Ally" }]
            },
            new CoalitionDefinition
            {
                Id = "south", Name = "South", Color = "#E3B341",
                Alliances = [new AllianceInfo { Id = 20, Name = "Them" }]
            }
        ],
        AllianceColors = [new AllianceColorOverride { Id = 30, Name = "Pinned", Color = "#1F9D55" }]
    };

    private static StandingsIndex Index(long? own) =>
        new(Data, own is { } id ? new AllianceInfo { Id = id, Name = "Ours" } : null);

    [Fact]
    public void Classify_OwnAllianceCoalitionAndOthers()
    {
        var index = Index(10);
        Assert.Equal(StandingRelation.Own, index.Classify(10));
        Assert.Equal(StandingRelation.Coalition, index.Classify(11));
        Assert.Equal(StandingRelation.Neutral, index.Classify(20));
        Assert.Equal(StandingRelation.Neutral, index.Classify(null));
        Assert.Equal("North", index.OwnCoalition?.Name);
    }

    [Fact]
    public void Classify_WithoutOwnAlliance_NothingIsFriendly()
    {
        var index = Index(null);
        Assert.False(index.IsFriendly(10));
        Assert.False(index.IsFriendly(11));
    }

    [Fact]
    public void Classify_AllianceOutsideAnyCoalition_OnlyItselfIsFriendly()
    {
        var index = Index(99);
        Assert.Equal(StandingRelation.Own, index.Classify(99));
        Assert.Equal(StandingRelation.Neutral, index.Classify(11));
    }

    [Fact]
    public void HolderFor_UsesCoalitionColour_ThenPinned_ThenUnique()
    {
        var index = Index(10);
        var coalition = index.HolderFor(11);
        Assert.Equal("#D68BD9", coalition.ColorHex);
        Assert.Equal("c:north", coalition.GroupKey);
        Assert.Equal("North", coalition.GroupName);

        Assert.Equal("#1F9D55", index.HolderFor(30).ColorHex);

        Assert.Equal("North · Ally", coalition.Label);
        var loner = index.HolderFor(12345, new AllianceInfo { Id = 12345, Name = "Lone Wolves", Ticker = "WOLF" });
        Assert.Equal("Lone Wolves", loner.GroupName);
        Assert.Equal("[WOLF] Lone Wolves", loner.Label);
        Assert.Equal(StandingsIndex.UniqueColor(12345), loner.ColorHex);
        Assert.Matches("^#[0-9A-F]{6}$", loner.ColorHex);
    }

    [Fact]
    public void UniqueColor_IsStableAndDiffersBetweenAlliances()
    {
        Assert.Equal(StandingsIndex.UniqueColor(99003581), StandingsIndex.UniqueColor(99003581));
        var colors = Enumerable.Range(0, 50).Select(i => StandingsIndex.UniqueColor(99000000 + i)).ToHashSet();
        Assert.True(colors.Count >= 48);
    }

    private static IntelKillmailDetails Kill(params int?[] attackerAlliances) => new()
    {
        KillmailId = 1,
        Attackers = attackerAlliances.Select((a, i) => new IntelKillmailAttacker { CharacterId = 100 + i, AllianceId = a }).ToList()
    };

    [Fact]
    public void FriendlyKill_NeedsMajorityOfPlayerAttackers()
    {
        var index = Index(10);
        Assert.True(KillmailStanding.IsFriendlyKill(Kill(10, 11, 20), index));
        Assert.False(KillmailStanding.IsFriendlyKill(Kill(10, 20), index)); // half is not a majority
        Assert.False(KillmailStanding.IsFriendlyKill(Kill(20, 20, 10), index));
        Assert.False(KillmailStanding.IsFriendlyKill(Kill(10, 11), Index(null)));
    }

    [Fact]
    public void FriendlyKill_IgnoresNpcAttackers()
    {
        var index = Index(10);
        var killmail = new IntelKillmailDetails
        {
            KillmailId = 2,
            Attackers =
            [
                new IntelKillmailAttacker { CharacterId = 1, AllianceId = 10 },
                new IntelKillmailAttacker { CharacterId = null, CorporationId = 1000125 },
                new IntelKillmailAttacker { CharacterId = null, CorporationId = 1000125 }
            ]
        };
        Assert.True(KillmailStanding.IsFriendlyKill(killmail, index));
    }
}

public sealed class TerritoryColorAssignerTests
{
    // A line of 40 alliances, 3 systems each, every alliance gated to the next.
    private static (Dictionary<long, long> Groups, List<(long, long)> Links) Chain(int alliances)
    {
        var groups = new Dictionary<long, long>();
        var links = new List<(long, long)>();
        for (var system = 1L; system <= alliances * 3; system++)
        {
            groups[system] = 1000 + ((system - 1) / 3);
            if (system > 1) links.Add((system - 1, system));
        }

        return (groups, links);
    }

    [Fact]
    public void NeighboursGetClearlyDifferentColours_AndEveryAllianceItsOwn()
    {
        var (groups, links) = Chain(40);
        var colors = TerritoryColorAssigner.Assign(groups, links);

        Assert.Equal(40, colors.Count);
        Assert.Equal(40, colors.Values.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        for (long id = 1000; id < 1039; id++)
        {
            var distance = TerritoryColorAssigner.Distance(TerritoryColorAssigner.ToLab(colors[id]), TerritoryColorAssigner.ToLab(colors[id + 1]));
            Assert.True(distance > 30, $"{id} {colors[id]} vs {colors[id + 1]}: ΔE {distance:0}");
        }
    }

    [Fact]
    public void FixedColoursAreKept_AndNeighboursAvoidThem()
    {
        var (groups, links) = Chain(2);
        var colors = TerritoryColorAssigner.Assign(groups, links, new Dictionary<long, string> { [1000] = "#E3B341" });

        Assert.Equal("#E3B341", colors[1000]);
        Assert.True(TerritoryColorAssigner.Distance(TerritoryColorAssigner.ToLab("#E3B341"), TerritoryColorAssigner.ToLab(colors[1001])) > 30);
    }

    [Fact]
    public void SameMapGivesSameColours()
    {
        var (groups, links) = Chain(25);
        var shuffled = groups.Reverse().ToDictionary(x => x.Key, x => x.Value);
        Assert.Equal(TerritoryColorAssigner.Assign(groups, links), TerritoryColorAssigner.Assign(shuffled, Enumerable.Reverse(links).ToList()));
    }
}
