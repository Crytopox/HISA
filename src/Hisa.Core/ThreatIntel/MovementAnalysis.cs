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
/// Turns user-reported sightings into movement legs, a typical travel pace and frequently visited systems. Intel is
/// sparse and noisy, so paces and staging systems are estimates.
/// </summary>
public static class MovementAnalysis
{
    private const double MinimumMinutesPerJump = 0.5;
    /// <summary>Legs slower than this are treated as gaps in reporting, not travel pace.</summary>
    private const double TravelLegCeilingMinutesPerJump = 8;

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

    public const int CampMinReports = 3;
    public static readonly TimeSpan CampMinSpan = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan CampExpiry = TimeSpan.FromMinutes(30);

    /// <summary>
    /// A gate camp: the latest run of reports all in one system, at least 3 distinct reports over 20+ minutes, with the
    /// last one under 30 minutes old. A fleet passing through never builds a run like that.
    /// </summary>
    public static CampInfo? DetectCamp(IReadOnlyList<HostileSighting> sightings, DateTime nowUtc)
    {
        if (sightings.Count == 0) return null;
        var ordered = sightings.Where(s => !s.IsVictim).OrderBy(s => s.TimestampUtc).ToList();
        if (ordered.Count == 0) return null;
        var last = ordered[^1];
        if (nowUtc - last.TimestampUtc > CampExpiry) return null;

        var run = new List<HostileSighting>();
        for (var i = ordered.Count - 1; i >= 0 && ordered[i].SystemId == last.SystemId; i--) run.Add(ordered[i]);
        var reports = run.Select(s => s.ReportKey).Distinct().Count();
        var since = run[^1].TimestampUtc;
        if (reports < CampMinReports || last.TimestampUtc - since < CampMinSpan) return null;
        return new CampInfo(last.SystemId, last.SystemName, since, reports);
    }
}

/// <summary>Where a pilot or group has been sitting, since when, and how many reports back it up.</summary>
public sealed record CampInfo(long SystemId, string SystemName, DateTime SinceUtc, int Reports)
{
    public string Describe(DateTime nowUtc) => $"camping {SystemName} for {Math.Max(1, (int)(nowUtc - SinceUtc).TotalMinutes)}m";
}
