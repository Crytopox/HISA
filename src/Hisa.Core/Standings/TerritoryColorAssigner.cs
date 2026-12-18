using System.Globalization;

namespace Hisa.Core.Standings;

/// <summary>
/// Gives each sov territory group (an alliance, or a coalition) a colour that stands apart from its neighbours on the
/// map. Groups that touch by gate must differ the most; groups one system apart should differ too; after that every
/// group gets a colour nobody else has, while the palette lasts. Deterministic: the same sov map gives the same colours.
/// </summary>
public static class TerritoryColorAssigner
{
    /// <summary>Colours this far apart (CIE76 ΔE) already read as clearly different; more distance gains nothing.</summary>
    private const double DirectEnough = 45;
    private const double NearEnough = 30;

    /// <summary>The candidate colours: hues around the wheel at a few saturation / lightness levels that read on a dark map.</summary>
    public static readonly IReadOnlyList<string> Palette = BuildPalette();

    /// <param name="groupBySystem">Owning group per system (only claimed systems).</param>
    /// <param name="links">Stargate links between systems.</param>
    /// <param name="fixedColors">Groups whose colour is set (coalition colours, pinned alliances); others avoid them.</param>
    public static Dictionary<long, string> Assign(
        IReadOnlyDictionary<long, long> groupBySystem,
        IEnumerable<(long From, long To)> links,
        IReadOnlyDictionary<long, string>? fixedColors = null)
    {
        fixedColors ??= new Dictionary<long, string>();
        var neighbours = new Dictionary<long, List<long>>();
        foreach (var (from, to) in links)
        {
            if (from == to) continue;
            (neighbours.TryGetValue(from, out var a) ? a : neighbours[from] = []).Add(to);
            (neighbours.TryGetValue(to, out var b) ? b : neighbours[to] = []).Add(from);
        }

        // Group adjacency: direct (a gate between their systems) and near (one system in between).
        var direct = new Dictionary<long, HashSet<long>>();
        var near = new Dictionary<long, HashSet<long>>();
        var size = new Dictionary<long, int>();
        foreach (var (system, group) in groupBySystem)
        {
            size[group] = size.GetValueOrDefault(group) + 1;
            if (!neighbours.TryGetValue(system, out var hop1)) continue;
            foreach (var n1 in hop1)
            {
                if (groupBySystem.TryGetValue(n1, out var g1) && g1 != group) Add(direct, group, g1);
                if (!neighbours.TryGetValue(n1, out var hop2)) continue;
                foreach (var n2 in hop2)
                {
                    if (n2 != system && groupBySystem.TryGetValue(n2, out var g2) && g2 != group) Add(near, group, g2);
                }
            }
        }

        var colors = new Dictionary<long, string>();
        var lab = new Dictionary<long, Lab>();
        foreach (var (group, color) in fixedColors)
        {
            colors[group] = color;
            lab[group] = ToLab(color);
        }

        var usage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var color in colors.Values) usage[color] = usage.GetValueOrDefault(color) + 1;
        var paletteLab = Palette.Select(ToLab).ToArray();

        // Biggest territories pick first; ties by id so the result never depends on dictionary order.
        foreach (var group in size.Keys.Where(g => !colors.ContainsKey(g)).OrderByDescending(g => size[g]).ThenBy(g => g))
        {
            var directLab = Others(direct, group, lab);
            var nearLab = Others(near, group, lab);
            var best = -1;
            (double Direct, int Unused, double Near, double All) bestScore = default;
            for (var i = 0; i < Palette.Count; i++)
            {
                var candidate = paletteLab[i];
                var score = (
                    Direct: Math.Min(MinDistance(candidate, directLab), DirectEnough),
                    Unused: usage.GetValueOrDefault(Palette[i]) == 0 ? 1 : -usage.GetValueOrDefault(Palette[i]),
                    Near: Math.Min(MinDistance(candidate, nearLab), NearEnough),
                    All: MinDistance(candidate, lab.Values));
                if (best < 0 || Better(score, bestScore))
                {
                    best = i;
                    bestScore = score;
                }
            }

            colors[group] = Palette[best];
            lab[group] = paletteLab[best];
            usage[Palette[best]] = usage.GetValueOrDefault(Palette[best]) + 1;
        }

        return colors;
    }

    private static bool Better((double Direct, int Unused, double Near, double All) a, (double Direct, int Unused, double Near, double All) b)
    {
        if (Math.Abs(a.Direct - b.Direct) > 0.01) return a.Direct > b.Direct;
        if (a.Unused != b.Unused) return a.Unused > b.Unused;
        if (Math.Abs(a.Near - b.Near) > 0.01) return a.Near > b.Near;
        return a.All > b.All + 0.01;
    }

    private static void Add(Dictionary<long, HashSet<long>> map, long a, long b)
    {
        (map.TryGetValue(a, out var set) ? set : map[a] = []).Add(b);
        (map.TryGetValue(b, out var other) ? other : map[b] = []).Add(a);
    }

    private static List<Lab> Others(Dictionary<long, HashSet<long>> map, long group, Dictionary<long, Lab> lab) =>
        map.TryGetValue(group, out var set) ? set.Where(lab.ContainsKey).Select(g => lab[g]).ToList() : [];

    private static double MinDistance(Lab color, IEnumerable<Lab> others)
    {
        var min = 100.0;
        foreach (var other in others) min = Math.Min(min, Distance(color, other));
        return min;
    }

    internal readonly record struct Lab(double L, double A, double B);

    internal static double Distance(Lab x, Lab y) =>
        Math.Sqrt(((x.L - y.L) * (x.L - y.L)) + ((x.A - y.A) * (x.A - y.A)) + ((x.B - y.B) * (x.B - y.B)));

    internal static Lab ToLab(string hex)
    {
        var value = hex.TrimStart('#');
        if (value.Length != 6 || !int.TryParse(value, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var rgb))
        {
            return new Lab(50, 0, 0);
        }

        static double Linear(int c)
        {
            var v = c / 255.0;
            return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        var r = Linear((rgb >> 16) & 0xFF);
        var g = Linear((rgb >> 8) & 0xFF);
        var b = Linear(rgb & 0xFF);
        var x = (0.4124 * r + 0.3576 * g + 0.1805 * b) / 0.95047;
        var y = 0.2126 * r + 0.7152 * g + 0.0722 * b;
        var z = (0.0193 * r + 0.1192 * g + 0.9505 * b) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t) + (16.0 / 116);
        var fx = F(x);
        var fy = F(y);
        var fz = F(z);
        return new Lab((116 * fy) - 16, 500 * (fx - fy), 200 * (fy - fz));
    }

    private static List<string> BuildPalette()
    {
        var colors = new List<string>();
        // Three tones per hue, interleaved so early picks spread around the wheel.
        (double S, double L)[] tones = [(0.72, 0.58), (0.55, 0.42), (0.60, 0.72)];
        const int hues = 24;
        foreach (var (s, l) in tones)
        {
            for (var i = 0; i < hues; i++)
            {
                colors.Add(StandingsIndex.HslHex((i * 360.0 / hues + (s < 0.6 ? 7.5 : 0)) / 360.0, s, l));
            }
        }

        return colors;
    }
}
