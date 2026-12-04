using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

public sealed record GroupMember(long CharacterId, string Name, long CorporationId, long? AllianceId);

/// <summary>A cluster of pilots repeatedly seen together.</summary>
public sealed class InferredGroup
{
    /// <summary>Stable while the core members stay the same: the lowest character id in the group.</summary>
    public required long Key { get; init; }
    public required IReadOnlyList<GroupMember> Members { get; init; }
    /// <summary>Sum of the decayed pair weights inside the group, normalised per member (higher = tighter group).</summary>
    public double Cohesion { get; init; }
}

/// <summary>
/// Clusters pilots from co-sightings (same intel line, same killmail). Each pair's weight decays with age, so a
/// group seen together last night outweighs one seen together three weeks ago. Pairs above the threshold are joined
/// with union-find; pilots with no strong partner stay solo.
/// </summary>
public static class GroupInference
{
    public static readonly TimeSpan HalfLife = TimeSpan.FromDays(3);
    public const double IntelWeight = 1.0;
    // A shared killmail is hard evidence of flying together; intel lines often lump unrelated names.
    public const double KillmailWeight = 1.5;
    /// <summary>Roughly "seen together twice recently", or many times long ago.</summary>
    public const double LinkThreshold = 1.4;
    private const int MaxGroupSize = 60;

    public static IReadOnlyList<InferredGroup> Infer(
        IReadOnlyCollection<GroupMember> pilots,
        IEnumerable<HostileCoSighting> coSightings,
        DateTime nowUtc)
    {
        var byId = pilots.GroupBy(p => p.CharacterId).ToDictionary(g => g.Key, g => g.First());
        var weights = PairWeights(coSightings, byId.Keys.ToHashSet(), nowUtc);

        var parent = byId.Keys.ToDictionary(id => id, id => id);
        long Find(long x)
        {
            while (parent[x] != x)
            {
                parent[x] = parent[parent[x]];
                x = parent[x];
            }

            return x;
        }

        var size = byId.Keys.ToDictionary(id => id, _ => 1);
        foreach (var ((a, b), weight) in weights.OrderByDescending(w => w.Value))
        {
            if (weight < LinkThreshold) break;
            var ra = Find(a);
            var rb = Find(b);
            if (ra == rb || size[ra] + size[rb] > MaxGroupSize) continue;
            if (size[ra] < size[rb]) (ra, rb) = (rb, ra);
            parent[rb] = ra;
            size[ra] += size[rb];
        }

        var groups = new List<InferredGroup>();
        foreach (var cluster in byId.Keys.GroupBy(Find))
        {
            var ids = cluster.ToHashSet();
            if (ids.Count < 2) continue;
            var internalWeight = weights.Where(w => ids.Contains(w.Key.A) && ids.Contains(w.Key.B)).Sum(w => w.Value);
            groups.Add(new InferredGroup
            {
                Key = ids.Min(),
                Members = ids.Select(id => byId[id]).OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList(),
                Cohesion = Math.Round(internalWeight / ids.Count, 2)
            });
        }

        return groups.OrderByDescending(g => g.Members.Count).ThenByDescending(g => g.Cohesion).ToList();
    }

    public static Dictionary<(long A, long B), double> PairWeights(
        IEnumerable<HostileCoSighting> coSightings, IReadOnlySet<long> pilots, DateTime nowUtc)
    {
        var weights = new Dictionary<(long, long), double>();
        foreach (var c in coSightings)
        {
            if (c.CharacterA == c.CharacterB || !pilots.Contains(c.CharacterA) || !pilots.Contains(c.CharacterB)) continue;
            var key = c.CharacterA < c.CharacterB ? (c.CharacterA, c.CharacterB) : (c.CharacterB, c.CharacterA);
            var age = Math.Max(0, (nowUtc - c.TimestampUtc).TotalDays);
            var weight = (c.Source == HostileSightingSource.Killmail ? KillmailWeight : IntelWeight)
                         * Math.Pow(0.5, age / HalfLife.TotalDays);
            weights[key] = weights.GetValueOrDefault(key) + weight;
        }

        return weights;
    }
}
