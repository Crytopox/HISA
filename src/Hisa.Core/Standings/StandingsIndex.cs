using System.Globalization;
using Hisa.Core.Models;

namespace Hisa.Core.Standings;

/// <summary>
/// Immutable lookup built from the coalition data and the user's own alliance: who is friendly, and what colour and
/// name an alliance's space gets on the map. Rebuilt whenever either input changes.
/// </summary>
public sealed class StandingsIndex
{
    public static readonly StandingsIndex Empty = new(new CoalitionDataSet(), null);

    private readonly Dictionary<long, CoalitionDefinition> _coalitionByAllianceId = [];
    private readonly Dictionary<long, AllianceColorOverride> _overrideByAllianceId = [];
    private readonly Dictionary<long, AllianceInfo> _knownAlliances = [];
    private readonly CoalitionDefinition? _ownCoalition;

    public StandingsIndex(CoalitionDataSet data, AllianceInfo? ownAlliance)
    {
        Data = data;
        OwnAlliance = ownAlliance is { Id: > 0 } ? ownAlliance : null;
        foreach (var coalition in data.Coalitions)
        {
            foreach (var alliance in coalition.Alliances.Where(a => a.Id > 0))
            {
                _coalitionByAllianceId.TryAdd(alliance.Id, coalition);
                _knownAlliances.TryAdd(alliance.Id, alliance);
            }
        }

        foreach (var entry in data.AllianceColors.Where(a => a.Id > 0))
        {
            _overrideByAllianceId.TryAdd(entry.Id, entry);
            _knownAlliances.TryAdd(entry.Id, new AllianceInfo { Id = entry.Id, Name = entry.Name, Ticker = entry.Ticker });
        }

        if (OwnAlliance is not null)
        {
            _ownCoalition = _coalitionByAllianceId.GetValueOrDefault(OwnAlliance.Id);
        }
    }

    public CoalitionDataSet Data { get; }
    public AllianceInfo? OwnAlliance { get; }
    public CoalitionDefinition? OwnCoalition => _ownCoalition;

    public CoalitionDefinition? CoalitionOf(long? allianceId) =>
        allianceId is > 0 ? _coalitionByAllianceId.GetValueOrDefault(allianceId.Value) : null;

    /// <summary>An alliance named in the coalition data, if any (with ticker).</summary>
    public AllianceInfo? KnownAlliance(long allianceId) => _knownAlliances.GetValueOrDefault(allianceId);

    public StandingRelation Classify(long? allianceId)
    {
        if (allianceId is not > 0 || OwnAlliance is null) return StandingRelation.Neutral;
        if (allianceId.Value == OwnAlliance.Id) return StandingRelation.Own;
        return _ownCoalition is not null && ReferenceEquals(CoalitionOf(allianceId), _ownCoalition)
            ? StandingRelation.Coalition
            : StandingRelation.Neutral;
    }

    public bool IsFriendly(long? allianceId) => Classify(allianceId) != StandingRelation.Neutral;

    /// <summary>
    /// The map colour and territory group of an alliance's space: its coalition's colour when it is in one, else a
    /// pinned colour, else a colour unique to the alliance.
    /// </summary>
    /// <param name="assignedAllianceColor">Map-aware colour for the alliance view (see <see cref="TerritoryColorAssigner"/>).</param>
    /// <param name="assignedLooseColor">Map-aware colour for an alliance in no coalition, in the coalition view.</param>
    public SovereigntyHolder HolderFor(long allianceId, AllianceInfo? alliance = null, string? assignedAllianceColor = null,
        string? assignedLooseColor = null)
    {
        var relation = Classify(allianceId);
        var known = KnownAlliance(allianceId);
        var name = !string.IsNullOrWhiteSpace(alliance?.Name) ? alliance!.Name : known?.Name;
        if (string.IsNullOrWhiteSpace(name)) name = $"Alliance {allianceId.ToString(CultureInfo.InvariantCulture)}";
        var ticker = !string.IsNullOrWhiteSpace(alliance?.Ticker) ? alliance!.Ticker : known?.Ticker;
        // Per-alliance view: a pinned colour, else one unique to the alliance (also for coalition members).
        var pinnedColor = PinnedColor(allianceId);
        var allianceColor = pinnedColor ?? assignedAllianceColor ?? UniqueColor(allianceId);
        var looseColor = pinnedColor ?? assignedLooseColor ?? allianceColor;
        if (CoalitionOf(allianceId) is { } coalition)
        {
            return new SovereigntyHolder(allianceId, coalition.Color, "c:" + coalition.Id, coalition.Name, relation,
                $"{coalition.Name} · {(string.IsNullOrWhiteSpace(ticker) ? name : ticker)}", allianceColor, name);
        }

        return new SovereigntyHolder(allianceId, looseColor, "a:" + allianceId.ToString(CultureInfo.InvariantCulture), name, relation,
            string.IsNullOrWhiteSpace(ticker) ? name : $"[{ticker}] {name}", allianceColor, name);
    }

    /// <summary>A stable, well-spread colour for an id (golden-ratio hue walk), the same on every run.</summary>
    public static string UniqueColor(long id)
    {
        var mixed = unchecked((ulong)id * 0x9E3779B97F4A7C15UL);
        var hue = (mixed >> 11) * (1.0 / (1UL << 53));
        var saturation = 0.55 + ((mixed >> 3) & 0xF) / 15.0 * 0.20;
        var lightness = 0.50 + ((mixed >> 7) & 0xF) / 15.0 * 0.12;
        return HslToHex(hue, saturation, lightness);
    }

    internal static string HslHex(double h, double s, double l) => HslToHex(h, s, l);

    /// <summary>A colour pinned to this alliance in the coalition data, if any.</summary>
    public string? PinnedColor(long allianceId) => _overrideByAllianceId.TryGetValue(allianceId, out var pinned) ? pinned.Color : null;

    private static string HslToHex(double h, double s, double l)
    {
        double Channel(double t)
        {
            var q = l < 0.5 ? l * (1 + s) : l + s - l * s;
            var p = 2 * l - q;
            if (t < 0) t += 1;
            if (t > 1) t -= 1;
            if (t < 1.0 / 6) return p + (q - p) * 6 * t;
            if (t < 0.5) return q;
            if (t < 2.0 / 3) return p + (q - p) * (2.0 / 3 - t) * 6;
            return p;
        }

        static int Byte(double v) => (int)Math.Round(Math.Clamp(v, 0, 1) * 255);
        return string.Create(CultureInfo.InvariantCulture,
            $"#{Byte(Channel(h + 1.0 / 3)):X2}{Byte(Channel(h)):X2}{Byte(Channel(h - 1.0 / 3)):X2}");
    }
}
