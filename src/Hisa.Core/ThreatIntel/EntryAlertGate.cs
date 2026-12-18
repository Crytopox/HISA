using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Why an entry alerts now.</summary>
public enum EntryAlertReason
{
    /// <summary>A threat not alerted on before (or back after a quiet spell).</summary>
    New,
    /// <summary>A watchlisted pilot or corporation not alerted on before for this entry.</summary>
    Watchlist,
    /// <summary>The entry grew a lot since its last alert.</summary>
    Grew,
    /// <summary>The entry's threat level went up since its last alert.</summary>
    LevelUp
}

/// <summary>One alert for one tracker entry.</summary>
/// <param name="Key">The entry's unit key.</param>
/// <param name="Pilot">Who the alert names: the watchlist pick when there is one, else the entry's top threat.</param>
/// <param name="Watch">The watchlist match the alert is for, if any (one per alert, the most important).</param>
/// <param name="Size">Pilots in the entry.</param>
/// <param name="Sequence">Counts this entry's alerts, so each one is distinct to the alert engine.</param>
public sealed record EntryAlert(
    string Key,
    EntryAlertReason Reason,
    TrackedHostile Pilot,
    ThreatWatchEntry? Watch,
    int Size,
    int Score,
    ThreatLevel Level,
    int Sequence);

/// <summary>
/// Turns the pilots sighted since the last check into at most one alert per tracker entry: a threat alerts when it first
/// shows up, and again only when it changes in a way that matters (a watchlisted member, much bigger, more dangerous),
/// no more than once every few minutes unless a watchlist match is new. When several members are on the watchlist, the
/// alert is for the most important one. Entries keep their alert state when their key changes (a pilot joining a fleet,
/// a fleet splitting): a new key takes over the state of the entry that shares most of its pilots.
/// </summary>
public sealed class EntryAlertGate
{
    private readonly Dictionary<string, State> _states = new(StringComparer.Ordinal);

    /// <summary>Least time between two alerts for one entry (a new watchlist match does not wait).</summary>
    public TimeSpan Throttle { get; init; } = TimeSpan.FromMinutes(5);
    /// <summary>An entry unseen for this long alerts again as new when it shows up.</summary>
    public TimeSpan QuietBeforeNew { get; init; } = TimeSpan.FromMinutes(20);
    /// <summary>Alert state is dropped after this long without a sighting.</summary>
    public TimeSpan Forget { get; init; } = TimeSpan.FromHours(3);

    /// <summary>
    /// Decides the alerts for the pilots sighted since the last call.
    /// </summary>
    /// <param name="sighted">Pilots with a new sighting, ready to alert on (profile or watchlist known).</param>
    /// <param name="unitOf">The tracker entry holding a pilot (null when the pilot is not placed yet).</param>
    /// <param name="watchRank">Importance of a watchlist entry: lower is more important (its place in the watchlist).</param>
    public IReadOnlyList<EntryAlert> Decide(
        IReadOnlyCollection<TrackedHostile> sighted,
        Func<string, HostileGroupView?> unitOf,
        Func<ThreatWatchEntry, int> watchRank,
        DateTime nowUtc)
    {
        foreach (var stale in _states.Where(s => nowUtc - s.Value.LastSeenUtc > Forget).Select(s => s.Key).ToList()) _states.Remove(stale);
        if (sighted.Count == 0) return [];

        var alerts = new List<EntryAlert>();
        foreach (var (key, unit, pilots) in GroupByEntry(sighted, unitOf))
        {
            var members = unit?.ActiveMembers ?? pilots;
            var names = members.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var p in pilots) names.Add(p.Name);
            var size = Math.Max(names.Count, Math.Max(unit?.ActiveSize ?? 0, pilots.Max(p => p.LastSighting.ReportedCount)));
            var scored = members.Concat(pilots).Where(m => m.Profile is not null).ToList();
            var score = Math.Max(unit?.MaxScore ?? 0, scored.Count == 0 ? 0 : scored.Max(m => m.Profile!.Score));
            var level = (ThreatLevel)Math.Max((int)(unit?.Level ?? ThreatLevel.Unknown),
                scored.Count == 0 ? (int)ThreatLevel.Unknown : scored.Max(m => (int)m.Profile!.Level));

            var state = _states.GetValueOrDefault(key) ?? Inherit(key, names);
            var watched = pilots.Concat(members)
                .Where(m => m.Watch is { Mode: ThreatWatchMode.Priority })
                .DistinctBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .OrderBy(m => m.Watch!.IsCorporation ? 1 : 0)
                .ThenBy(m => watchRank(m.Watch!))
                .ThenByDescending(m => m.Profile?.Score ?? 0)
                .ToList();
            var newWatch = watched.FirstOrDefault(m => state is null || !state.WatchAlerted.Contains(WatchId(m)));

            EntryAlertReason? reason = null;
            if (state is null || nowUtc - state.LastSeenUtc >= QuietBeforeNew) reason = EntryAlertReason.New;
            else if (newWatch is not null) reason = EntryAlertReason.Watchlist;
            else if (nowUtc - state.LastAlertUtc >= Throttle)
            {
                if (size >= state.AlertedSize * 1.5 && size - state.AlertedSize >= 5) reason = EntryAlertReason.Grew;
                else if (level > state.AlertedLevel && level != ThreatLevel.Unknown) reason = EntryAlertReason.LevelUp;
            }

            state ??= new State();
            state.Names = names;
            state.LastSeenUtc = nowUtc;
            _states[key] = state;
            if (reason is null) continue;

            var pick = newWatch ?? watched.FirstOrDefault()
                       ?? pilots.OrderByDescending(p => p.Profile?.Score ?? 0).ThenByDescending(p => p.LastSighting.TimestampUtc).First();
            foreach (var m in watched) state.WatchAlerted.Add(WatchId(m));
            state.LastAlertUtc = nowUtc;
            state.AlertedSize = size;
            state.AlertedLevel = level;
            state.Sequence++;
            alerts.Add(new EntryAlert(key, reason.Value, pick, pick.Watch is { Mode: ThreatWatchMode.Priority } w ? w : null, size, score, level,
                state.Sequence));
        }

        return alerts;
    }

    /// <summary>
    /// Pilots by the entry they belong to. A pilot not placed yet goes with others named in the same intel report (they are
    /// most likely one gang), and with the entry of any of those that is placed.
    /// </summary>
    private static List<(string Key, HostileGroupView? Unit, List<TrackedHostile> Pilots)> GroupByEntry(
        IEnumerable<TrackedHostile> sighted, Func<string, HostileGroupView?> unitOf)
    {
        var placed = new List<(TrackedHostile Pilot, HostileGroupView? Unit)>();
        foreach (var pilot in sighted) placed.Add((pilot, unitOf(pilot.Name)));
        var unitByReport = placed.Where(p => p.Unit is { IsSolo: false } && p.Pilot.LastSighting.ReportKey.Length > 0)
            .GroupBy(p => p.Pilot.LastSighting.ReportKey)
            .ToDictionary(g => g.Key, g => g.First().Unit);
        var pilotsByReport = placed.GroupBy(p => p.Pilot.LastSighting.ReportKey).ToDictionary(g => g.Key, g => g.Count());

        var groups = new Dictionary<string, (HostileGroupView? Unit, List<TrackedHostile> Pilots)>(StringComparer.Ordinal);
        foreach (var (pilot, unit) in placed)
        {
            var report = pilot.LastSighting.ReportKey;
            var entry = unit is { IsSolo: false } ? unit
                : report.Length > 0 && unitByReport.TryGetValue(report, out var mates) ? mates
                : unit;
            var key = entry is { IsSolo: false } ? KeyOf(entry)
                : report.Length > 0 && pilotsByReport[report] > 1 ? $"r:{report}"
                : entry is not null ? KeyOf(entry) : $"p:{pilot.Name}";
            if (!groups.TryGetValue(key, out var group)) groups[key] = group = (entry is { IsSolo: false } ? entry : null, []);
            group.Pilots.Add(pilot);
        }

        return groups.Select(g => (g.Key, g.Value.Unit, g.Value.Pilots)).ToList();
    }

    private static string KeyOf(HostileGroupView unit) => unit.UnitKey is { Length: > 0 } k ? k
        : unit.IsSolo && unit.ActiveMembers.Count > 0 ? $"p:{unit.ActiveMembers[0].Name}" : $"g:{unit.Key}";

    /// <summary>The state of the entry sharing the most pilots with this one (a pilot who joined a fleet, a fleet that split).</summary>
    private State? Inherit(string key, HashSet<string> names) =>
        _states.Where(s => s.Key != key)
            .Select(s => (State: s.Value, Shared: s.Value.Names.Count(names.Contains)))
            .Where(x => x.Shared > 0)
            .OrderByDescending(x => x.Shared)
            .ThenByDescending(x => x.State.LastSeenUtc)
            .Select(x => x.State.Copy())
            .FirstOrDefault();

    private static string WatchId(TrackedHostile m) => m.Watch!.IsCorporation ? $"c:{m.Watch.Name}" : $"p:{m.Name}";

    private sealed class State
    {
        public HashSet<string> Names { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> WatchAlerted { get; private init; } = new(StringComparer.OrdinalIgnoreCase);
        public DateTime LastSeenUtc { get; set; }
        public DateTime LastAlertUtc { get; set; }
        public int AlertedSize { get; set; }
        public ThreatLevel AlertedLevel { get; set; }
        public int Sequence { get; set; }

        public State Copy() => new()
        {
            Names = new HashSet<string>(Names, StringComparer.OrdinalIgnoreCase),
            WatchAlerted = new HashSet<string>(WatchAlerted, StringComparer.OrdinalIgnoreCase),
            LastSeenUtc = LastSeenUtc,
            LastAlertUtc = LastAlertUtc,
            AlertedSize = AlertedSize,
            AlertedLevel = AlertedLevel,
            Sequence = Sequence
        };
    }
}
