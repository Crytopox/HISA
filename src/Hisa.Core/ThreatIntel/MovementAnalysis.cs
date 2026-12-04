using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>One move between two consecutive sightings in different systems.</summary>
public sealed record MovementLeg(
    long FromSystemId,
    string FromSystemName,
    long ToSystemId,
    string ToSystemName,
    DateTime FromUtc,
    DateTime ToUtc,
    int? Jumps)
{
    public TimeSpan Elapsed => ToUtc - FromUtc;

    /// <summary>Minutes per jump implied by this leg; null when the hop count is unknown or zero.</summary>
    public double? MinutesPerJump => Jumps is > 0 ? Elapsed.TotalMinutes / Jumps.Value : null;
}

public sealed class MovementSummary
{
    public IReadOnlyList<MovementLeg> Legs { get; init; } = [];
    /// <summary>Median minutes per jump over legs that look like continuous travel (not a long gap in reports).</summary>
    public double? TypicalMinutesPerJump { get; init; }
    public long LastSystemId { get; init; }
    public string LastSystemName { get; init; } = string.Empty;
    public DateTime LastSeenUtc { get; init; }
    /// <summary>Systems seen on ≥2 different days in the history window, most-seen first: likely staging / home.</summary>
    public IReadOnlyList<(long SystemId, string SystemName, int Days)> FrequentSystems { get; init; } = [];

    public string Describe()
    {
        if (Legs.Count == 0) return "Stationary — seen in one system";
        var last = Legs[^1];
        var leg = last.Jumps is { } j
            ? $"{last.FromSystemName} → {last.ToSystemName} ({j}j in {FormatSpan(last.Elapsed)})"
            : $"{last.FromSystemName} → {last.ToSystemName} ({FormatSpan(last.Elapsed)})";
        return TypicalMinutesPerJump is { } pace ? $"{leg} · ~{pace:0.#} min/jump" : leg;
    }

    internal static string FormatSpan(TimeSpan span) => span.TotalMinutes < 1 ? "<1m"
        : span.TotalHours < 1 ? $"{(int)span.TotalMinutes}m"
        : span.TotalDays < 1 ? $"{(int)span.TotalHours}h {span.Minutes:00}m"
        : $"{(int)span.TotalDays}d";
}

/// <summary>
/// Turns user-reported sightings into movement legs and a "where could they be now" estimate. Intel is sparse and
/// noisy, so everything here is a guess with a confidence that decays with time since the last report.
/// </summary>
public static class MovementAnalysis
{
    public const double DefaultMinutesPerJump = 1.5;
    private const double MinimumMinutesPerJump = 0.5;
    /// <summary>Legs slower than this are treated as gaps in reporting, not travel pace.</summary>
    private const double TravelLegCeilingMinutesPerJump = 8;
    public static readonly TimeSpan FrontierHorizon = TimeSpan.FromMinutes(60);
    private const int MaxFrontierRadius = 12;

    public static MovementSummary Summarize(IReadOnlyList<HostileSighting> sightings, JumpGraph graph)
    {
        var ordered = sightings.OrderBy(s => s.TimestampUtc).ToList();
        if (ordered.Count == 0) return new MovementSummary();

        var legs = new List<MovementLeg>();
        var previous = ordered[0];
        foreach (var current in ordered.Skip(1))
        {
            if (current.SystemId == previous.SystemId)
            {
                previous = current;
                continue;
            }

            legs.Add(new MovementLeg(previous.SystemId, previous.SystemName, current.SystemId, current.SystemName,
                previous.TimestampUtc, current.TimestampUtc, graph.Distance(previous.SystemId, current.SystemId)));
            previous = current;
        }

        var paces = legs.Select(l => l.MinutesPerJump)
            .Where(p => p is >= MinimumMinutesPerJump and <= TravelLegCeilingMinutesPerJump)
            .Select(p => p!.Value)
            .Order()
            .ToList();
        double? typical = paces.Count == 0 ? null : paces[paces.Count / 2];

        var frequent = ordered
            .GroupBy(s => s.SystemId)
            .Select(g => (SystemId: g.Key, SystemName: g.First().SystemName, Days: g.Select(s => s.TimestampUtc.Date).Distinct().Count()))
            .Where(x => x.Days >= 2)
            .OrderByDescending(x => x.Days)
            .Take(3)
            .ToList();

        var last = ordered[^1];
        return new MovementSummary
        {
            Legs = legs,
            TypicalMinutesPerJump = typical,
            LastSystemId = last.SystemId,
            LastSystemName = last.SystemName,
            LastSeenUtc = last.TimestampUtc,
            FrequentSystems = frequent
        };
    }

    /// <summary>
    /// Systems the pilot/group could have reached since the last sighting, each with a 0–1 confidence. Closer systems
    /// score higher; the whole estimate fades out over <see cref="FrontierHorizon"/>.
    /// </summary>
    public static Dictionary<long, double> PossibleLocations(MovementSummary movement, JumpGraph graph, DateTime nowUtc)
    {
        var result = new Dictionary<long, double>();
        if (movement.LastSystemId == 0) return result;
        var elapsed = nowUtc - movement.LastSeenUtc;
        if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
        if (elapsed >= FrontierHorizon) return result;

        var pace = Math.Max(MinimumMinutesPerJump, movement.TypicalMinutesPerJump ?? DefaultMinutesPerJump);
        var radius = (int)Math.Clamp(Math.Floor(elapsed.TotalMinutes / pace), 0, MaxFrontierRadius);
        var fade = 1.0 - elapsed.TotalMinutes / FrontierHorizon.TotalMinutes;
        foreach (var (systemId, hops) in graph.WithinRadius(movement.LastSystemId, radius))
        {
            // Spread belief over the reachable area: the last system keeps the most, the edge the least.
            var spread = radius == 0 ? 1.0 : 1.0 - 0.75 * hops / (double)radius;
            result[systemId] = Math.Round(fade * spread, 3);
        }

        return result;
    }
}
