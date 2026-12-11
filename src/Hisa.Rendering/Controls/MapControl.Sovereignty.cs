using Avalonia;
using Avalonia.Media;
using Hisa.Core.Models;

namespace Hisa.Rendering.Controls;

/// <summary>Alliance / coalition territory: sov holder colours and, in universe mode, territory name labels.</summary>
public sealed partial class MapControl
{
    /// <summary>Connected systems with one holder group smaller than this get no label.</summary>
    internal const int MinTerritoryLabelSystems = 3;

    internal sealed record TerritoryCluster(string GroupKey, string Name, string ColorHex, int SystemCount, double X, double Y);

    private MapGraph? _territoryGraph;
    private bool _territoryByAlliance;
    private List<TerritoryCluster> _territoryClusters = [];
    private readonly Dictionary<string, FormattedText> _territoryLabelCache = new(StringComparer.Ordinal);

    private bool ShouldShowTerritoryLabels() =>
        IsSovereigntyColorMode(NodeBackgroundColorMode) && ShouldShowUniverseRegionLabels();

    private static bool IsSovereigntyColorMode(MapNodeColorMode mode) =>
        mode is MapNodeColorMode.Sovereignty or MapNodeColorMode.SovereigntyAlliances;

    private static Color GetSovereigntyAllianceColor(MapNode node) =>
        node.SovHolder is { } holder
            ? ParsedColors.ColorOr(string.IsNullOrEmpty(holder.AllianceColorHex) ? holder.ColorHex : holder.AllianceColorHex, "#98A6B8")
            : ParsedColors.Color("#98A6B8");

    /// <summary>The territory group a holder falls in: its coalition, or (by alliance) the alliance itself.</summary>
    private static (string Key, string Name, string ColorHex) TerritoryGroupOf(SovereigntyHolder holder, bool byAlliance) =>
        byAlliance
            ? (holder.AllianceGroupKey,
               string.IsNullOrWhiteSpace(holder.AllianceName) ? holder.GroupName : holder.AllianceName,
               string.IsNullOrEmpty(holder.AllianceColorHex) ? holder.ColorHex : holder.AllianceColorHex)
            : (holder.GroupKey, holder.GroupName, holder.ColorHex);

    /// <summary>Colour square plus gap drawn before the holder name.</summary>
    private const double SovHolderSwatchWidth = 11.0;

    private FormattedText CreateSovHolderText(SovereigntyHolder holder, double fontSize)
    {
        var color = MapTypography.ReadableColor(ParsedColors.ColorOr(holder.ColorHex, "#98A6B8"));
        var text = string.IsNullOrWhiteSpace(holder.Label) ? holder.GroupName : holder.Label;
        return CreateMapText(text, fontSize, GetCachedBrush(color), FontWeight.Medium);
    }

    private void DrawSovHolderSwatch(DrawingContext context, SovereigntyHolder holder, Point topLeft, double lineHeight)
    {
        const double size = 7.0;
        var rect = new Rect(topLeft.X, topLeft.Y + ((lineHeight - size) / 2.0), size, size);
        context.FillRectangle(GetCachedBrush(ParsedColors.ColorOr(holder.ColorHex, "#98A6B8")), rect, 2);
    }

    private static Color GetSovereigntyColor(MapNode node) =>
        node.SovHolder is { } holder ? ParsedColors.ColorOr(holder.ColorHex, "#98A6B8") : ParsedColors.Color("#98A6B8");

    /// <summary>
    /// Groups systems held by the same coalition (or alliance, if in none) into gate-connected territories, largest
    /// first. Each territory gets one label at the mean position of its systems.
    /// </summary>
    internal static List<TerritoryCluster> BuildTerritoryClusters(MapGraph graph, int minSystems = MinTerritoryLabelSystems,
        bool byAlliance = false)
    {
        var byId = new Dictionary<long, MapNode>(graph.Nodes.Count);
        foreach (var node in graph.Nodes)
        {
            if (node.SovHolder is not null) byId[node.Id] = node;
        }

        var neighbours = new Dictionary<long, List<long>>();
        foreach (var link in graph.Links)
        {
            if (!byId.TryGetValue(link.FromId, out var from) || !byId.TryGetValue(link.ToId, out var to) ||
                !string.Equals(TerritoryGroupOf(from.SovHolder!, byAlliance).Key, TerritoryGroupOf(to.SovHolder!, byAlliance).Key,
                    StringComparison.Ordinal))
            {
                continue;
            }

            (neighbours.TryGetValue(from.Id, out var a) ? a : neighbours[from.Id] = []).Add(to.Id);
            (neighbours.TryGetValue(to.Id, out var b) ? b : neighbours[to.Id] = []).Add(from.Id);
        }

        var seen = new HashSet<long>();
        var clusters = new List<TerritoryCluster>();
        var stack = new Stack<long>();
        foreach (var start in byId.Values)
        {
            if (!seen.Add(start.Id)) continue;
            stack.Push(start.Id);
            int count = 0;
            double sumX = 0, sumY = 0;
            while (stack.Count > 0)
            {
                var node = byId[stack.Pop()];
                count++;
                sumX += node.X;
                sumY += node.Y;
                if (!neighbours.TryGetValue(node.Id, out var next)) continue;
                foreach (var id in next)
                {
                    if (seen.Add(id)) stack.Push(id);
                }
            }

            if (count < minSystems) continue;
            var group = TerritoryGroupOf(start.SovHolder!, byAlliance);
            clusters.Add(new TerritoryCluster(group.Key, group.Name, group.ColorHex, count, sumX / count, sumY / count));
        }

        clusters.Sort((x, y) => y.SystemCount.CompareTo(x.SystemCount));
        return clusters;
    }

    private void EnsureTerritoryClusters()
    {
        var byAlliance = NodeBackgroundColorMode == MapNodeColorMode.SovereigntyAlliances;
        if (ReferenceEquals(_territoryGraph, Graph) && _territoryByAlliance == byAlliance) return;
        _territoryGraph = Graph;
        _territoryByAlliance = byAlliance;
        _territoryClusters = Graph is null || Graph.Nodes.Count == 0 ? [] : BuildTerritoryClusters(Graph, byAlliance: byAlliance);
    }

    private FormattedText GetTerritoryLabel(TerritoryCluster cluster)
    {
        var key = cluster.Name + "|" + cluster.ColorHex;
        if (_territoryLabelCache.TryGetValue(key, out var text)) return text;
        var color = BlendColors(ParsedColors.ColorOr(cluster.ColorHex, "#98A6B8"), Colors.White, 0.45);
        text = CreateMapText(cluster.Name, 15, new Avalonia.Media.Immutable.ImmutableSolidColorBrush(color), FontWeight.SemiBold);
        _territoryLabelCache[key] = text;
        return text;
    }

    private void DrawUniverseTerritoryLabels(DrawingContext context)
    {
        if (!ShouldShowTerritoryLabels() || Graph is null) return;
        EnsureTerritoryClusters();
        if (_territoryClusters.Count == 0) return;

        var progress = GetUniverseRegionLabelZoomProgress();
        var opacity = 0.72 + (0.20 * progress);
        var largest = _territoryClusters[0].SystemCount;
        var placed = new List<Rect>();
        foreach (var cluster in _territoryClusters)
        {
            // Bigger territories get bigger names; overlapping smaller ones are skipped.
            var sizeFactor = Math.Sqrt(cluster.SystemCount / (double)Math.Max(largest, 1));
            var scale = (0.70 + (0.55 * sizeFactor)) * (0.80 + (0.25 * progress));
            var label = GetTerritoryLabel(cluster);
            var center = ToScreenPoint(cluster.X, cluster.Y);
            var width = (label.Width + 14.0) * scale;
            var height = (label.Height + 6.0) * scale;
            var rect = new Rect(center.X - (width / 2.0), center.Y - (height / 2.0), width, height);
            if (placed.Any(r => r.Intersects(rect.Inflate(2)))) continue;
            placed.Add(rect);

            using var _ = context.PushOpacity(opacity);
            var accent = ParsedColors.ColorOr(cluster.ColorHex, "#98A6B8");
            context.FillRectangle(ParsedColors.Brush("#CC101822"), rect, 4);
            context.DrawRectangle(_penCache.Get(accent, 1.1), rect, 4);
            var origin = new Point(rect.Center.X - ((label.Width * scale) / 2.0), rect.Center.Y - ((label.Height * scale) / 2.0));
            using (context.PushTransform(Matrix.CreateScale(scale, scale) * Matrix.CreateTranslation(origin.X, origin.Y)))
            {
                context.DrawText(label, new Point(0, 0));
            }
        }
    }
}
