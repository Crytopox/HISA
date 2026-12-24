namespace Hisa.Core.ThreatIntel;

public enum RoamEvidenceKind
{
    Intel = 0,
    Killmail = 1,
    /// <summary>A recent kill looked up on zKill for one pilot (their side's size only, no names).</summary>
    Zkill = 2
}

/// <summary>One observation of a pilot or group: an intel line, a killmail HISA saw live, or a kill found on zKill.</summary>
/// <param name="Size">Pilots with them: intel's reported count, or their own side's attackers on a kill.</param>
/// <param name="Pilots">Pilots known to be there (their side of a killmail; the pilot themself for intel).</param>
/// <param name="Losses">Pilots of theirs who died on this killmail.</param>
public sealed record RoamEvidence(
    DateTime TimestampUtc,
    long SystemId,
    RoamEvidenceKind Kind,
    int Size,
    IReadOnlyCollection<long> Pilots,
    long? KillmailId = null,
    IReadOnlyCollection<long>? Losses = null,
    string? SystemName = null);

/// <summary>One roam: a run of activity without a long gap or a switch to a clearly different gang.</summary>
public sealed record RoamSession
{
    public required DateTime StartUtc { get; init; }
    public required DateTime EndUtc { get; init; }
    public IReadOnlyList<long> SystemIds { get; init; } = [];
    public string? LastSystemName { get; init; }
    public int PeakSize { get; init; }
    public int LatestSize { get; init; }
    public IReadOnlySet<long> Pilots { get; init; } = new HashSet<long>();
    public IReadOnlyList<long> KillmailIds { get; init; } = [];
    public IReadOnlySet<long> Lost { get; init; } = new HashSet<long>();
    public int Kills { get; init; }
    public int EvidenceCount { get; init; }

    public bool Contains(DateTime timeUtc) => timeUtc >= StartUtc && timeUtc <= EndUtc;
}

/// <summary>
/// Splits activity into roam sessions, so "right now" (size, roster, losses, score) comes from the current roam and an
/// earlier fleet the pilot has since left becomes context.
/// </summary>
public static class RoamSessions
{
    /// <summary>Nothing seen for this long starts a new roam.</summary>
    public static readonly TimeSpan Gap = TimeSpan.FromMinutes(60);
    /// <summary>A roam with nothing new for this long is over: two hours on, who they were with says nothing about now.</summary>
    public static readonly TimeSpan EndedAfter = TimeSpan.FromHours(2);
    /// <summary>A kill showing their side this many times smaller or bigger is a different gang.</summary>
    private const double SizeBreakRatio = 2.0;
    /// <summary>...when it shares less than this share of the smaller side's pilots (the roam's, or the kill's).</summary>
    private const double OverlapBreak = 0.3;
    /// <summary>A size jump this close to a known merge (crews joining a fleet) is the merge, not a different gang.</summary>
    public static readonly TimeSpan MergeGrace = TimeSpan.FromMinutes(15);

    /// <param name="mergeTimesUtc">When crews were merged into this fleet (see <see cref="FleetLinker"/>): a size jump around
    /// one of these is the merge, not a different gang.</param>
    public static IReadOnlyList<RoamSession> Split(IEnumerable<RoamEvidence> evidence, IEnumerable<DateTime>? mergeTimesUtc = null)
    {
        var merges = mergeTimesUtc?.ToList() ?? [];
        var sessions = new List<RoamSession>();
        Builder? current = null;
        foreach (var e in evidence.OrderBy(e => e.TimestampUtc))
        {
            if (current is null || StartsNew(current, e, merges))
            {
                if (current is not null) sessions.Add(current.Build());
                current = new Builder(e.TimestampUtc);
            }

            current.Add(e);
        }

        if (current is not null) sessions.Add(current.Build());
        return sessions;
    }

    /// <summary>The roam still going on, or null when the latest one has ended.</summary>
    public static RoamSession? Current(IReadOnlyList<RoamSession> sessions, DateTime nowUtc) =>
        sessions.Count > 0 && !IsEnded(sessions[^1], nowUtc) ? sessions[^1] : null;

    /// <summary>The most recent roam that is over (the one before the current, or the latest if it ended).</summary>
    public static RoamSession? Previous(IReadOnlyList<RoamSession> sessions, DateTime nowUtc)
    {
        if (sessions.Count == 0) return null;
        return Current(sessions, nowUtc) is null ? sessions[^1] : sessions.Count > 1 ? sessions[^2] : null;
    }

    public static bool IsEnded(RoamSession session, DateTime nowUtc) => nowUtc - session.EndUtc >= EndedAfter;

    /// <summary>How sure we are they're still together: 1 up to 30m, then fading to 0 when the roam ends at 2h.</summary>
    public static double Confidence(TimeSpan sinceLastEvidence)
    {
        var minutes = Math.Max(0, sinceLastEvidence.TotalMinutes);
        if (minutes <= 30) return 1;
        if (minutes < EndedAfter.TotalMinutes) return 1 - (minutes - 30) / (EndedAfter.TotalMinutes - 30);
        return 0;
    }

    private static bool StartsNew(Builder session, RoamEvidence e, IReadOnlyList<DateTime> merges)
    {
        if (e.TimestampUtc - session.LastUtc >= Gap) return true;
        if (e.Kind == RoamEvidenceKind.Intel || e.Size <= 0 || session.LatestSize <= 0) return false;
        var ratio = (double)Math.Max(e.Size, session.LatestSize) / Math.Max(1, Math.Min(e.Size, session.LatestSize));
        if (ratio < SizeBreakRatio) return false;
        // Crews merging into one fleet make it jump in size: that's the merge.
        if (merges.Any(m => (e.TimestampUtc - m).Duration() <= MergeGrace)) return false;
        // zKill kills carry no names: the size alone has to show a different gang.
        if (e.Kind == RoamEvidenceKind.Zkill) return true;
        var known = session.SidePilots;
        if (known.Count < 3) return false;
        // Part of a big fleet on a small kill (or a small gang joined by many) is still the same gang: compare against the
        // smaller side, so 14 of a known 140 on one mail don't look like strangers.
        var shared = e.Pilots.Count(known.Contains);
        return (double)shared / Math.Max(1, Math.Min(known.Count, e.Pilots.Count)) < OverlapBreak;
    }

    private sealed class Builder(DateTime start)
    {
        private readonly DateTime _start = start;
        private readonly List<long> _systems = [];
        private readonly HashSet<long> _pilots = [];
        private readonly HashSet<long> _lost = [];
        private readonly HashSet<long> _killmails = [];
        private readonly HashSet<long> _kills = [];
        private string? _lastSystemName;
        private int _peak;
        private int _evidence;

        public DateTime LastUtc { get; private set; } = start;
        public int LatestSize { get; private set; }
        /// <summary>Pilots seen on their side of a killmail this roam (intel names alone are too few to compare).</summary>
        public HashSet<long> SidePilots { get; } = [];

        public void Add(RoamEvidence e)
        {
            _evidence++;
            if (e.TimestampUtc > LastUtc) LastUtc = e.TimestampUtc;
            if (_systems.Count == 0 || _systems[^1] != e.SystemId) _systems.Add(e.SystemId);
            if (!string.IsNullOrWhiteSpace(e.SystemName)) _lastSystemName = e.SystemName;
            foreach (var p in e.Pilots) _pilots.Add(p);
            if (e.Kind == RoamEvidenceKind.Killmail) foreach (var p in e.Pilots) SidePilots.Add(p);
            if (e.Losses is { } losses) foreach (var l in losses) _lost.Add(l);
            if (e.KillmailId is { } id)
            {
                _killmails.Add(id);
                if (e.Pilots.Count > 0 && e.Size > 0) _kills.Add(id);
            }

            if (e.Size > 0)
            {
                LatestSize = e.Size;
                _peak = Math.Max(_peak, e.Size);
            }
        }

        public RoamSession Build() => new()
        {
            StartUtc = _start,
            EndUtc = LastUtc,
            SystemIds = _systems,
            LastSystemName = _lastSystemName,
            PeakSize = Math.Max(_peak, _pilots.Count),
            LatestSize = LatestSize,
            Pilots = _pilots,
            KillmailIds = _killmails.ToList(),
            Lost = _lost,
            Kills = _kills.Count,
            EvidenceCount = _evidence
        };
    }
}
