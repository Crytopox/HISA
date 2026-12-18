using Avalonia.Headless.XUnit;
using Hisa.Core.Models;
using Hisa.Rendering.Controls;

namespace Hisa.Rendering.Tests;

public sealed class TerritoryClusterTests
{
    private static MapNode Node(long id, double x, SovereigntyHolder? holder) =>
        new() { Id = id, Name = $"S{id}", X = x, Y = 0.5, SovHolder = holder };

    private static readonly SovereigntyHolder North = new(1, "#D68BD9", "c:north", "North", StandingRelation.Neutral);
    private static readonly SovereigntyHolder South = new(2, "#E3B341", "c:south", "South", StandingRelation.Neutral);

    [Fact]
    public void GroupsGateConnectedSystemsWithTheSameHolder()
    {
        // 1-2-3 North, 4 South, 5-6-7-8 North but not connected to 1-2-3 except through South.
        var nodes = new[]
        {
            Node(1, 0.1, North), Node(2, 0.2, North), Node(3, 0.3, North), Node(4, 0.4, South),
            Node(5, 0.5, North), Node(6, 0.6, North), Node(7, 0.7, North), Node(8, 0.8, North), Node(9, 0.9, null)
        };
        var links = new[] { (1, 2), (2, 3), (3, 4), (4, 5), (5, 6), (6, 7), (7, 8), (8, 9) }
            .Select(l => new MapLink { FromId = l.Item1, ToId = l.Item2 }).ToList();

        var clusters = MapControl.BuildTerritoryClusters(new MapGraph { Nodes = nodes, Links = links });

        Assert.Equal(2, clusters.Count);
        Assert.Equal(4, clusters[0].SystemCount); // largest first
        Assert.Equal(0.65, clusters[0].X, 3);
        Assert.Equal(3, clusters[1].SystemCount);
        Assert.All(clusters, c => Assert.Equal("North", c.Name));
    }

    [Fact]
    public void ByAlliance_SplitsACoalitionIntoItsAlliances()
    {
        var goons = North with { AllianceId = 1, AllianceName = "Goons", AllianceColorHex = "#111111" };
        var bees = North with { AllianceId = 2, AllianceName = "Bees", AllianceColorHex = "#222222" };
        var nodes = new[] { Node(1, 0.1, goons), Node(2, 0.2, goons), Node(3, 0.3, goons), Node(4, 0.4, bees), Node(5, 0.5, bees), Node(6, 0.6, bees) };
        var links = Enumerable.Range(1, 5).Select(i => new MapLink { FromId = i, ToId = i + 1 }).ToList();
        var graph = new MapGraph { Nodes = nodes, Links = links };

        Assert.Equal("North", Assert.Single(MapControl.BuildTerritoryClusters(graph)).Name);
        var byAlliance = MapControl.BuildTerritoryClusters(graph, byAlliance: true);
        Assert.Equal(["Bees", "Goons"], byAlliance.Select(c => c.Name).Order().ToArray());
        Assert.Contains(byAlliance, c => c.Name == "Goons" && c.ColorHex == "#111111");
    }

    [Fact]
    public void SmallTerritoriesGetNoLabel()
    {
        var nodes = new[] { Node(1, 0.1, South), Node(2, 0.2, South) };
        var links = new List<MapLink> { new() { FromId = 1, ToId = 2 } };
        Assert.Empty(MapControl.BuildTerritoryClusters(new MapGraph { Nodes = nodes, Links = links }));
    }

    [AvaloniaFact]
    public void SovHolderIndicator_AddsALineUnderTheSystemName()
    {
        var node = Node(1, 0.5, North with { Label = "North · FRT" });
        var map = new MapControl { Graph = new MapGraph { Nodes = [node], Links = [] } };
        var without = map.MeasureIndicatorLabelSize(node);
        map.ShowIndicatorSovHolder = true;
        var with = map.MeasureIndicatorLabelSize(node);
        Assert.True(with.Height > without.Height);
        Assert.True(with.Width >= without.Width);
    }
}
