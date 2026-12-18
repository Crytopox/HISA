using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

public sealed record GroupMember(long CharacterId, string Name, long CorporationId, long? AllianceId);

/// <summary>A cluster of pilots repeatedly seen together.</summary>
public sealed record InferredGroup
{
    /// <summary>Stable while the core members stay the same: the lowest character id in the group.</summary>
    public required long Key { get; init; }
    public required IReadOnlyList<GroupMember> Members { get; init; }
    /// <summary>Sum of the decayed pair weights inside the group, normalised per member (higher = tighter group).</summary>
    public double Cohesion { get; init; }
}

/// <summary>
/// Clusters pilots who usually fly together, from co-sightings (same intel line, same side of a killmail). This is the
/// long view ("usually flies with"); who is with whom tonight is <see cref="GroupPresence"/>'s job.
/// <para>Each co-sighting's weight decays with age, shrinks with the size of the report (one of 40 on a blob's mail says
/// little about who someone flies with), and a burst of reports of the same pair (one fight's dozen killmails) counts
/// once. Clusters then merge only when enough of their members are linked, so a few pilots who flew in two different
/// gangs can't chain those gangs (or a whole alliance) into one group.</para>
/// </summary>
public static class GroupInference
{
    /// <summary>Only the last couple of days feed groups (older co-sightings aren't read), so pairings fade within a day.</summary>
    public static readonly TimeSpan HalfLife = TimeSpan.FromDays(1);
    public const double IntelWeight = 1.0;
    // A shared killmail is hard evidence of flying together; intel lines often lump unrelated names.
    public const double KillmailWeight = 1.5;
    /// <summary>Roughly "seen together twice recently", or several times over the last couple of days.</summary>
    public const double LinkThreshold = 1.4;
    /// <summary>Reports naming up to this many others count in full; bigger ones are scaled down (blob fights, local dumps).</summary>
    public const int SmallGangOthers = 10;
    /// <summary>Reports of the same pair this close together are one sighting (a fight's killmails, repeated intel).</summary>
    public static readonly TimeSpan BurstWindow = TimeSpan.FromMinutes(10);
    /// <summary>Two clusters merge only when at least this share of their member pairs is strongly linked.</summary>
    public const double MergeDensity = 0.3;
    private const int MaxGroupSize = 60;

    public static IReadOnlyList<InferredGroup> Infer(
        IReadOnlyCollection<GroupMember> pilots,
        IEnumerable<HostileCoSighting> coSightings,
        DateTime nowUtc)
    {
        var byId = pilots.GroupBy(p => p.CharacterId).ToDictionary(g => g.Key, g => g.First());
        var weights = PairWeights(coSightings, byId.Keys.ToHashSet(), nowUtc);
        var strong = new Dictionary<long, HashSet<long>>();
        foreach (var ((a, b), weight) in weights)
        {
            if (weight < LinkThreshold) continue;
            (strong.TryGetValue(a, out var la) ? la : strong[a] = []).Add(b);
            (strong.TryGetValue(b, out var lb) ? lb : strong[b] = []).Add(a);
        }

        // Agglomerative, strongest pair first. A merge needs a dense enough set of strong links between the two clusters
        // (average linkage), not just the one pair: single links chain unrelated gangs through their shared pilots.
        var clusterOf = byId.Keys.ToDictionary(id => id, id => id);
        var clusters = byId.Keys.ToDictionary(id => id, id => new HashSet<long> { id });
        foreach (var ((a, b), weight) in weights.OrderByDescending(w => w.Value).ThenBy(w => w.Key))
        {
            if (weight < LinkThreshold) break;
            var ca = clusterOf[a];
            var cb = clusterOf[b];
            if (ca == cb) continue;
            var setA = clusters[ca];
            var setB = clusters[cb];
            if (setA.Count + setB.Count > MaxGroupSize) continue;
            var links = setA.Sum(u => strong.TryGetValue(u, out var n) ? n.Count(setB.Contains) : 0);
            if (links < MergeDensity * setA.Count * setB.Count) continue;
            if (setA.Count < setB.Count) (ca, cb, setA, setB) = (cb, ca, setB, setA);
            setA.UnionWith(setB);
            foreach (var id in setB) clusterOf[id] = ca;
            clusters.Remove(cb);
        }

        var groups = new List<InferredGroup>();
        foreach (var ids in clusters.Values)
        {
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
        var byPair = new Dictionary<(long, long), List<(DateTime At, double Weight)>>();
        foreach (var c in coSightings)
        {
            if (c.CharacterA == c.CharacterB || !pilots.Contains(c.CharacterA) || !pilots.Contains(c.CharacterB)) continue;
            var key = c.CharacterA < c.CharacterB ? (c.CharacterA, c.CharacterB) : (c.CharacterB, c.CharacterA);
            var age = Math.Max(0, (nowUtc - c.TimestampUtc).TotalDays);
            var weight = (c.Source == HostileSightingSource.Killmail ? KillmailWeight : IntelWeight)
                         * Math.Pow(0.5, age / HalfLife.TotalDays)
                         * SizeFactor(c.EventSize);
            (byPair.TryGetValue(key, out var list) ? list : byPair[key] = []).Add((c.TimestampUtc, weight));
        }

        var weights = new Dictionary<(long, long), double>(byPair.Count);
        foreach (var (key, list) in byPair)
        {
            list.Sort((x, y) => x.At.CompareTo(y.At));
            double total = 0, burst = 0;
            DateTime? last = null;
            foreach (var (at, weight) in list)
            {
                if (last is { } previous && at - previous <= BurstWindow)
                {
                    burst = Math.Max(burst, weight);
                }
                else
                {
                    total += burst;
                    burst = weight;
                }

                last = at;
            }

            weights[key] = total + burst;
        }

        return weights;
    }

    /// <summary>1 for a small gang's report; falls as more pilots share it.</summary>
    public static double SizeFactor(int eventSize) =>
        eventSize <= SmallGangOthers + 1 ? 1.0 : (double)SmallGangOthers / (eventSize - 1);
}
