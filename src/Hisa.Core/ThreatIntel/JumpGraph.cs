using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Stargate adjacency with hop-count queries. Immutable once built; safe to share across threads.</summary>
public sealed class JumpGraph
{
    private readonly Dictionary<long, long[]> _adjacency;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<(long, long), int?> _distanceCache = new();

    public const int DefaultMaxDepth = 40;

    public JumpGraph(IEnumerable<(long From, long To)> links)
    {
        var lists = new Dictionary<long, List<long>>();
        foreach (var (from, to) in links)
        {
            (lists.TryGetValue(from, out var a) ? a : lists[from] = []).Add(to);
            (lists.TryGetValue(to, out var b) ? b : lists[to] = []).Add(from);
        }

        _adjacency = lists.ToDictionary(p => p.Key, p => p.Value.Distinct().ToArray());
    }

    public static JumpGraph FromMapGraph(MapGraph graph) => new(graph.Links.Select(l => (l.FromId, l.ToId)));

    public static JumpGraph Empty { get; } = new([]);

    public bool Contains(long systemId) => _adjacency.ContainsKey(systemId);

    /// <summary>Hops between two systems, or null when unreachable within <paramref name="maxDepth"/>.</summary>
    public int? Distance(long from, long to, int maxDepth = DefaultMaxDepth)
    {
        if (from == to) return 0;
        var key = from < to ? (from, to) : (to, from);
        if (_distanceCache.TryGetValue(key, out var cached))
        {
            // Cached at the default depth: a hop count is valid if within the limit; "unreachable" only for deeper limits.
            if (cached is { } hops) return hops <= maxDepth ? hops : null;
            if (maxDepth <= DefaultMaxDepth) return null;
        }

        if (maxDepth != DefaultMaxDepth) return ComputeDistance(from, to, maxDepth);
        if (_distanceCache.Count > 50_000) _distanceCache.Clear();
        var computed = ComputeDistance(from, to, maxDepth);
        _distanceCache[key] = computed;
        return computed;
    }

    private int? ComputeDistance(long from, long to, int maxDepth)
    {
        if (!_adjacency.ContainsKey(from) || !_adjacency.ContainsKey(to)) return null;
        var seen = new HashSet<long> { from };
        var frontier = new List<long> { from };
        for (var depth = 1; depth <= maxDepth && frontier.Count > 0; depth++)
        {
            var next = new List<long>();
            foreach (var node in frontier)
            {
                foreach (var neighbour in _adjacency[node])
                {
                    if (neighbour == to) return depth;
                    if (seen.Add(neighbour)) next.Add(neighbour);
                }
            }

            frontier = next;
        }

        return null;
    }

    /// <summary>
    /// Shortest stargate route from <paramref name="from"/> to <paramref name="to"/>, both ends included, or null when
    /// unreachable within <paramref name="maxDepth"/> jumps.
    /// </summary>
    public IReadOnlyList<long>? Path(long from, long to, int maxDepth = DefaultMaxDepth)
    {
        if (from == to) return [from];
        if (!_adjacency.ContainsKey(from) || !_adjacency.ContainsKey(to)) return null;
        var previous = new Dictionary<long, long> { [from] = from };
        var frontier = new List<long> { from };
        for (var depth = 1; depth <= maxDepth && frontier.Count > 0; depth++)
        {
            var next = new List<long>();
            foreach (var node in frontier)
            {
                foreach (var neighbour in _adjacency[node])
                {
                    if (!previous.TryAdd(neighbour, node)) continue;
                    if (neighbour == to)
                    {
                        var route = new List<long> { to };
                        for (var step = node; step != from; step = previous[step]) route.Add(step);
                        route.Add(from);
                        route.Reverse();
                        return route;
                    }

                    next.Add(neighbour);
                }
            }

            frontier = next;
        }

        return null;
    }

    /// <summary>Every system within <paramref name="radius"/> hops of <paramref name="origin"/>, with its distance.</summary>
    public Dictionary<long, int> WithinRadius(long origin, int radius)
    {
        var distances = new Dictionary<long, int>();
        if (!_adjacency.ContainsKey(origin)) return distances;
        distances[origin] = 0;
        var frontier = new List<long> { origin };
        for (var depth = 1; depth <= radius && frontier.Count > 0; depth++)
        {
            var next = new List<long>();
            foreach (var node in frontier)
            {
                foreach (var neighbour in _adjacency[node])
                {
                    if (distances.TryAdd(neighbour, depth)) next.Add(neighbour);
                }
            }

            frontier = next;
        }

        return distances;
    }
}
