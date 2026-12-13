namespace Hisa.Core.ThreatIntel;

/// <summary>Every weight and threshold <see cref="FleetLinker"/> uses.</summary>
public sealed record FleetLinkOptions
{
    public static FleetLinkOptions Default { get; } = new();

    /// <summary>Only units seen this recently take part.</summary>
    public TimeSpan ActiveWindow { get; init; } = TimeSpan.FromMinutes(45);
    /// <summary>A unit quiet for longer than <see cref="ActiveWindow"/> stays in its fleet this long, while the fleet is active.</summary>
    public TimeSpan QuietMemory { get; init; } = TimeSpan.FromHours(2);
    /// <summary>Evidence loses half its weight every this long.</summary>
    public TimeSpan HalfLife { get; init; } = TimeSpan.FromMinutes(20);

    public double SharedKillmail { get; init; } = 0.30;
    public double SharedKillmailCap { get; init; } = 0.60;
    public double Overlap { get; init; } = 0.25;
    public TimeSpan OverlapWindow { get; init; } = TimeSpan.FromMinutes(30);
    public double SharedIntel { get; init; } = 0.25;
    public double SharedIntelCap { get; init; } = 0.40;
    public double SameSystem { get; init; } = 0.15;
    public double SameSystemCap { get; init; } = 0.30;
    public TimeSpan SameSystemWindow { get; init; } = TimeSpan.FromMinutes(10);
    /// <summary>Adjacent systems count this share of <see cref="SameSystem"/>.</summary>
    public double AdjacentShare { get; init; } = 0.5;
    public double SamePath { get; init; } = 0.20;
    public int PathStops { get; init; } = 3;
    public TimeSpan PathWindow { get; init; } = TimeSpan.FromMinutes(15);
    public double SameCorporation { get; init; } = 0.25;
    public double SameAlliance { get; init; } = 0.15;

    /// <summary>A system with this many attackers of one side on its mails within <see cref="BigFightWindow"/> is a big fight.</summary>
    public int BigFightAttackers { get; init; } = 30;
    public TimeSpan BigFightWindow { get; init; } = TimeSpan.FromMinutes(15);
    /// <summary>In a big fight, the system and affiliation signals count this much more.</summary>
    public double BigFightMultiplier { get; init; } = 1.3;

    /// <summary>Two sightings this close in time, further apart than <see cref="ApartJumps"/>, can't be one fleet.</summary>
    public TimeSpan ApartWindow { get; init; } = TimeSpan.FromMinutes(5);
    public int ApartJumps { get; init; } = 3;
    /// <summary>Separate apart-vetoes count only when at least this far apart (one fight seen twice is one veto).</summary>
    public TimeSpan VetoSpacing { get; init; } = TimeSpan.FromMinutes(15);

    /// <summary>Units of two different known alliances never score above this.</summary>
    public double CrossAllianceCap { get; init; } = 0.40;
    /// <summary>Affiliation and system alone (outside a big fight) score at most this: a possible link, never a merge.</summary>
    public double CircumstantialCap { get; init; } = 0.59;

    public double PossibleAt { get; init; } = 0.40;
    public double MergeAt { get; init; } = 0.60;
    /// <summary>A merged pair splits once its score has been under this for <see cref="StayMergedFor"/>.</summary>
    public double StayMergedAbove { get; init; } = 0.35;
    public TimeSpan StayMergedFor { get; init; } = TimeSpan.FromMinutes(20);
    /// <summary>A merged pair splits on this many separate vetoes.</summary>
    public int VetoesToSplit { get; init; } = 2;

    /// <summary>Pair state is kept this long after the units went quiet, so a returning unit picks up where it was.</summary>
    public TimeSpan PairMemory { get; init; } = TimeSpan.FromHours(2);

    // "Fighting alongside" hints for another alliance on the same side.
    public TimeSpan HintWindow { get; init; } = TimeSpan.FromMinutes(30);
    public int HintMails { get; init; } = 3;
    public TimeSpan HintSpread { get; init; } = TimeSpan.FromMinutes(10);
    public int HintPilots { get; init; } = 3;
    public double HintSideShare { get; init; } = 0.10;
    /// <summary>Hulls whose damage lands on everyone nearby (bombers, dreadnoughts, titans): a misfire puts them on mails.</summary>
    public IReadOnlySet<int> AreaShipGroups { get; init; } = new HashSet<int>
        { EveShipGroups.StealthBomber, EveShipGroups.Dreadnought, EveShipGroups.LancerDreadnought, EveShipGroups.Titan };
    /// <summary>Weapon groups that hit an area: smartbombs (72), bomb launchers (862), doomsdays (588), burst projectors (1815).</summary>
    public IReadOnlySet<int> AreaWeaponGroups { get; init; } = new HashSet<int> { 72, 862, 588, 1815 };
}

/// <summary>One crew (from <see cref="GroupInference"/>) or solo pilot, with what was seen of it lately.</summary>
/// <param name="Key">The unit's key ("g:..." or "p:...").</param>
/// <param name="FirstSeenUtc">When the unit was first seen: the oldest unit names a fleet.</param>
/// <param name="AllianceId">Dominant alliance, null when unknown.</param>
/// <param name="CorporationId">Dominant corporation, null when unknown.</param>
public sealed record FleetUnit(
    string Key,
    string Name,
    IReadOnlySet<long> Members,
    DateTime FirstSeenUtc,
    long? CorporationId,
    long? AllianceId,
    IReadOnlyList<FleetStop> Stops,
    bool IsSolo = false)
{
    public DateTime LastSeenUtc => Stops.Count == 0 ? DateTime.MinValue : Stops.Max(s => s.TimestampUtc);
}

/// <summary>Where a unit was seen: one intel line or killmail.</summary>
public sealed record FleetStop(DateTime TimestampUtc, long SystemId, string ReportKey, bool IsKillmail);

/// <summary>A live killmail with every attacker on it (not only the few recorded as sightings).</summary>
public sealed record FleetKillmail(long KillmailId, DateTime TimestampUtc, long SystemId,
    IReadOnlyList<FleetKillmailPilot> Attackers, FleetKillmailPilot? Victim);

public sealed record FleetKillmailPilot(long CharacterId, long? CorporationId, long? AllianceId, int? ShipTypeId = null, int? WeaponTypeId = null)
{
    /// <summary>The pilot's side: alliance, or corporation (negated) when they have none.</summary>
    public long AllyKey => AllianceId is > 0 ? AllianceId.Value : -(CorporationId ?? 0);
}

public enum FleetLinkStatus
{
    Separate = 0,
    Possible = 1,
    Merged = 2
}

public readonly record struct FleetPairKey
{
    public FleetPairKey(string a, string b) => (A, B) = string.CompareOrdinal(a, b) <= 0 ? (a, b) : (b, a);
    public string A { get; }
    public string B { get; }
    public bool Contains(string unit) => A == unit || B == unit;
    public override string ToString() => $"{A}|{B}";
}

/// <summary>How a pair stood after the last run: what hysteresis needs.</summary>
public sealed record FleetPairState(
    FleetLinkStatus Status,
    DateTime? MergedSinceUtc,
    DateTime? BelowSinceUtc,
    int Vetoes,
    DateTime? LastVetoUtc,
    double Score,
    DateTime UpdatedUtc);

/// <summary>Another alliance seen fighting on the same side as a fleet.</summary>
public sealed record FleetAlliedHint(long AllianceId, int Mails, int Pilots, DateTime FirstUtc, DateTime LastUtc)
{
    public override string ToString() => $"alliance {AllianceId}: {Mails} shared mails, up to {Pilots} pilots";
}

/// <summary>What <see cref="FleetLinker"/> carries from one run to the next.</summary>
public sealed record FleetLinkState
{
    public static FleetLinkState Empty { get; } = new();

    public IReadOnlyDictionary<FleetPairKey, FleetPairState> Pairs { get; init; } = new Dictionary<FleetPairKey, FleetPairState>();
    /// <summary>The fleet each unit was in last run (units in a fleet of their own included).</summary>
    public IReadOnlyDictionary<string, string> FleetKeyByUnit { get; init; } = new Dictionary<string, string>();
    /// <summary>When each unit joined the fleet it is in now; a fleet's founding units count from its forming.</summary>
    public IReadOnlyDictionary<string, DateTime> JoinedUtc { get; init; } = new Dictionary<string, DateTime>();
    public IReadOnlyDictionary<(string FleetKey, long AllianceId), FleetAlliedHint> Hints { get; init; } =
        new Dictionary<(string, long), FleetAlliedHint>();
}

/// <summary>The score of one pair of units this run.</summary>
/// <param name="HardEvidence">A shared same-side killmail or a shared intel line: required to merge.</param>
/// <param name="Veto">Why they can't be one fleet right now, or null.</param>
public sealed record FleetPairScore(
    string A,
    string B,
    double Score,
    FleetLinkStatus Status,
    bool HardEvidence,
    IReadOnlyList<string> Reasons,
    string? Veto,
    bool CrossAlliance);

/// <summary>A possible link from a fleet to another unit, for the UI ("maybe with ...").</summary>
public sealed record FleetPossibleLink(string UnitKey, string Name, double Score, IReadOnlyList<string> Reasons)
{
    public override string ToString() => $"{Name} ({Score:0.00}: {string.Join(", ", Reasons)})";
}

/// <summary>One fleet: a cluster of units, or a unit on its own.</summary>
/// <param name="Key">Fleet key: the key of its oldest crew, kept while the fleet lasts.</param>
/// <param name="Confidence">The weakest merged link holding the fleet together (1 for a single unit).</param>
/// <param name="Reasons">The strongest reasons its units were merged.</param>
/// <param name="JoinedUtc">When each unit joined (merge times: a size jump then is the merge, not a new gang).</param>
public sealed record LinkedFleet(
    string Key,
    string Name,
    IReadOnlyList<string> UnitKeys,
    double Confidence,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<FleetPossibleLink> PossibleLinks,
    IReadOnlyList<FleetAlliedHint> AlliedHints,
    IReadOnlyDictionary<string, DateTime> JoinedUtc);

public sealed record FleetLinkResult(IReadOnlyList<LinkedFleet> Fleets, IReadOnlyList<FleetPairScore> Pairs, FleetLinkState State);

/// <summary>
/// Links crews and solo pilots seen fighting together into fleets. A big fleet rarely lands on every killmail at once, so
/// evidence builds up gradually: shared killmails on the same side, partial overlap of each other's mails, shared intel
/// lines, being in the same place at the same time, the same recent path, and corp/alliance. Evidence fades with a
/// <see cref="FleetLinkOptions.HalfLife"/>. A merge needs a high score and hard evidence (a shared mail or intel line);
/// once merged a pair stays merged through a lull, splitting only after a sustained low score or repeated vetoes (seen on
/// opposite sides of a mail, or too far apart at the same time). Different alliances are never merged; when one keeps
/// fighting on the same side it is noted as a "fighting alongside" hint instead.
/// </summary>
public static class FleetLinker
{
    /// <summary>Keys of fleets of several units: this prefix and the key of the crew that founded the fleet.</summary>
    public const string FleetKeyPrefix = "f:";

    /// <summary>The founding unit's key in a fleet key (the key itself for a single unit).</summary>
    public static string UnitOfFleetKey(string fleetKey)
    {
        if (!fleetKey.StartsWith(FleetKeyPrefix, StringComparison.Ordinal)) return fleetKey;
        var unit = fleetKey[FleetKeyPrefix.Length..];
        var hash = unit.LastIndexOf('#');
        return hash > 0 && int.TryParse(unit[(hash + 1)..], out _) ? unit[..hash] : unit;
    }

    public static FleetLinkResult Link(
        IReadOnlyList<FleetUnit> units,
        IReadOnlyList<FleetKillmail> killmails,
        FleetLinkState previous,
        Func<long, long, int, int?> distance,
        DateTime nowUtc,
        FleetLinkOptions? options = null,
        Func<int, int?>? shipGroupOf = null,
        Func<int, int?>? weaponGroupOf = null)
    {
        var o = options ?? FleetLinkOptions.Default;
        var since = nowUtc - o.ActiveWindow;
        var active = units.Where(u => u.LastSeenUtc >= since && u.LastSeenUtc <= nowUtc.AddMinutes(1)).ToList();
        var byKey = active.ToDictionary(u => u.Key);
        var unitOf = new Dictionary<long, string>();
        foreach (var u in active)
            foreach (var m in u.Members)
                unitOf.TryAdd(m, u.Key);

        // Friendly fire (an attacker of the victim's own side, crew or fleet) says nothing about who fights with whom: such
        // attackers are left off the mail, so they create no link, veto, hint or kill.
        var mails = killmails.Where(k => k.TimestampUtc >= since && k.TimestampUtc <= nowUtc.AddMinutes(1))
            .OrderBy(k => k.TimestampUtc)
            .Select(k => k.Victim is not { } victim ? k : k with
            {
                Attackers = k.Attackers.Where(a => !IsFriendlyFire(a, victim, unitOf)).ToList()
            })
            .ToList();
        var bigFights = BigFights(mails, o);
        var context = new Context(o, nowUtc, distance, bigFights);

        // Per unit: the mails it attacked on (with its side), the mails it died on.
        var attacked = active.ToDictionary(u => u.Key, _ => new Dictionary<long, (DateTime At, long Side, long System)>());
        var died = active.ToDictionary(u => u.Key, _ => new HashSet<long>());
        foreach (var mail in mails)
        {
            foreach (var a in mail.Attackers)
                if (unitOf.TryGetValue(a.CharacterId, out var key))
                    attacked[key].TryAdd(mail.KillmailId, (mail.TimestampUtc, a.AllyKey, mail.SystemId));
            if (mail.Victim is { } v && unitOf.TryGetValue(v.CharacterId, out var vk)) died[vk].Add(mail.KillmailId);
        }

        // Candidate pairs: anything that puts two units in one place, plus pairs carried over.
        var candidates = new HashSet<FleetPairKey>();
        void Add(string a, string b)
        {
            if (a != b && byKey.ContainsKey(a) && byKey.ContainsKey(b)) candidates.Add(new FleetPairKey(a, b));
        }

        foreach (var mail in mails)
        {
            var on = mail.Attackers.Select(a => unitOf.GetValueOrDefault(a.CharacterId)).OfType<string>()
                .Concat(mail.Victim is { } v && unitOf.TryGetValue(v.CharacterId, out var vk) ? [vk] : []).Distinct().ToList();
            for (var i = 0; i < on.Count; i++)
                for (var j = i + 1; j < on.Count; j++)
                    Add(on[i], on[j]);
        }

        var stops = active.SelectMany(u => u.Stops.Where(s => s.TimestampUtc >= since).Select(s => (Unit: u.Key, Stop: s)))
            .OrderBy(x => x.Stop.TimestampUtc).ToList();
        for (var i = 0; i < stops.Count; i++)
        {
            for (var j = i + 1; j < stops.Count && stops[j].Stop.TimestampUtc - stops[i].Stop.TimestampUtc <= o.SameSystemWindow; j++)
            {
                var (a, b) = (stops[i], stops[j]);
                if (a.Unit == b.Unit) continue;
                if (a.Stop.ReportKey == b.Stop.ReportKey || a.Stop.SystemId == b.Stop.SystemId
                    || (b.Stop.TimestampUtc - a.Stop.TimestampUtc <= o.ApartWindow && distance(a.Stop.SystemId, b.Stop.SystemId, 1) is not null))
                {
                    Add(a.Unit, b.Unit);
                }
            }
        }

        foreach (var key in previous.Pairs.Keys) Add(key.A, key.B);

        // Score and step each pair.
        var scores = new List<FleetPairScore>();
        var pairStates = new Dictionary<FleetPairKey, FleetPairState>();
        foreach (var pair in candidates.OrderBy(p => p.A, StringComparer.Ordinal).ThenBy(p => p.B, StringComparer.Ordinal))
        {
            var (ua, ub) = (byKey[pair.A], byKey[pair.B]);
            var s = Score(ua, ub, attacked, died, context);
            var before = previous.Pairs.GetValueOrDefault(pair);
            var vetoNew = s.Veto is not null && (before?.LastVetoUtc is not { } lastVeto || s.VetoAtUtc - lastVeto >= o.VetoSpacing);
            var state = Step(before, s.Score, s.HardEvidence, s.Veto is not null, vetoNew ? s.VetoAtUtc : null, nowUtc, o);
            pairStates[pair] = state;
            scores.Add(new FleetPairScore(pair.A, pair.B, s.Score, state.Status, s.HardEvidence, s.Reasons, s.Veto, s.CrossAlliance));
        }

        // Clusters: merged pairs, strongest first, never joining two parts that hold a vetoed pair.
        var cannot = scores.Where(p => p.Veto is not null && p.Status != FleetLinkStatus.Merged)
            .Select(p => new FleetPairKey(p.A, p.B)).ToHashSet();
        var uf = new UnionFind(active.Select(u => u.Key));
        var used = new Dictionary<string, List<FleetPairScore>>();
        var edges = scores.Where(p => p.Status == FleetLinkStatus.Merged)
            .OrderByDescending(p => p.Score).ThenBy(p => p.A, StringComparer.Ordinal).ThenBy(p => p.B, StringComparer.Ordinal);
        var cutLinks = new List<FleetPairScore>();
        foreach (var edge in edges)
        {
            var (ra, rb) = (uf.Find(edge.A), uf.Find(edge.B));
            if (ra == rb) continue;
            var membersA = uf.Members(ra);
            var membersB = uf.Members(rb);
            if (membersA.Any(x => membersB.Any(y => cannot.Contains(new FleetPairKey(x, y)))))
            {
                cutLinks.Add(edge);
                continue;
            }

            var root = uf.Union(ra, rb);
            var list = (used.GetValueOrDefault(ra) ?? []).Concat(used.GetValueOrDefault(rb) ?? []).Append(edge).ToList();
            used.Remove(ra);
            used.Remove(rb);
            used[root] = list;
        }

        // A link cut to keep a vetoed pair apart isn't merged any more.
        foreach (var cut in cutLinks)
        {
            var key = new FleetPairKey(cut.A, cut.B);
            if (uf.Find(cut.A) != uf.Find(cut.B))
                pairStates[key] = pairStates[key] with { Status = FleetLinkStatus.Possible, MergedSinceUtc = null };
        }

        // Fleets: a unit on its own is keyed by itself. A fleet of several keeps last run's fleet key when any of its units
        // carries one (the fleet stays the same row as crews join or leave), else takes its oldest crew's: "f:" + that key.
        var fleets = new List<LinkedFleet>();
        var keyByUnit = new Dictionary<string, string>();
        var joined = new Dictionary<string, DateTime>();
        var takenKeys = new HashSet<string>();
        var clusters = active.GroupBy(u => uf.Find(u.Key)).Select(g => g.ToList())
            .OrderByDescending(c => c.Count).ThenBy(c => c.Min(u => u.FirstSeenUtc)).ToList();
        foreach (var cluster in clusters)
        {
            var oldest = cluster.OrderBy(u => u.IsSolo).ThenBy(u => u.FirstSeenUtc).ThenBy(u => u.Key, StringComparer.Ordinal).First();
            string fleetKey;
            if (cluster.Count == 1)
            {
                fleetKey = cluster[0].Key;
            }
            else
            {
                var carried = cluster.Select(u => previous.FleetKeyByUnit.GetValueOrDefault(u.Key))
                    .OfType<string>().Where(k => k.StartsWith(FleetKeyPrefix, StringComparison.Ordinal) && !takenKeys.Contains(k))
                    .GroupBy(k => k).OrderByDescending(g => g.Count())
                    .ThenBy(g => byKey.TryGetValue(UnitOfFleetKey(g.Key), out var ku) ? ku.FirstSeenUtc : DateTime.MaxValue)
                    .ThenBy(g => g.Key, StringComparer.Ordinal)
                    .Select(g => g.Key).FirstOrDefault();
                fleetKey = carried ?? FleetKeyPrefix + oldest.Key;
                for (var n = 2; takenKeys.Contains(fleetKey); n++) fleetKey = $"{FleetKeyPrefix}{oldest.Key}#{n}";
            }

            takenKeys.Add(fleetKey);
            var keyUnit = cluster.FirstOrDefault(u => u.Key == UnitOfFleetKey(fleetKey)) ?? oldest;

            var fleetJoined = new Dictionary<string, DateTime>();
            foreach (var u in cluster)
            {
                var stayed = previous.FleetKeyByUnit.GetValueOrDefault(u.Key) == fleetKey && previous.JoinedUtc.ContainsKey(u.Key);
                fleetJoined[u.Key] = stayed ? previous.JoinedUtc[u.Key] : nowUtc;
                keyByUnit[u.Key] = fleetKey;
                joined[u.Key] = fleetJoined[u.Key];
            }

            var links = used.GetValueOrDefault(uf.Find(cluster[0].Key)) ?? [];
            var unitSet = cluster.Select(u => u.Key).ToHashSet();
            var possible = scores.Where(p => p.Status == FleetLinkStatus.Possible && !p.CrossAlliance && p.Veto is null
                                             && unitSet.Contains(p.A) != unitSet.Contains(p.B))
                .Select(p => unitSet.Contains(p.A) ? (Other: p.B, Pair: p) : (Other: p.A, Pair: p))
                .GroupBy(x => x.Other).Select(g => g.MaxBy(x => x.Pair.Score))
                .OrderByDescending(x => x.Pair.Score).Take(5)
                .Select(x => new FleetPossibleLink(x.Other, byKey[x.Other].Name, Math.Round(x.Pair.Score, 2), x.Pair.Reasons))
                .ToList();

            fleets.Add(new LinkedFleet(
                fleetKey,
                keyUnit.Name,
                cluster.OrderBy(u => u.FirstSeenUtc).ThenBy(u => u.Key, StringComparer.Ordinal).Select(u => u.Key).ToList(),
                links.Count == 0 ? 1.0 : Math.Round(links.Min(l => l.Score), 2),
                links.OrderByDescending(l => l.Score).SelectMany(l => l.Reasons).Distinct().Take(4).ToList(),
                possible,
                [],
                fleetJoined));
        }

        // A unit that has gone quiet stays in its fleet while the fleet is still about and nothing has shown it anywhere else:
        // nobody reports every pilot of a 150-man fleet, and silence is no sign they left.
        var activeMembers = active.SelectMany(u => u.Members).ToHashSet();
        var fleetIndex = fleets.Select((f, i) => (f.Key, i)).Where(x => fleets[x.i].UnitKeys.Count > 1).ToDictionary(x => x.Key, x => x.i);
        foreach (var quiet in units.Where(u => u.LastSeenUtc < since && nowUtc - u.LastSeenUtc <= o.QuietMemory && !byKey.ContainsKey(u.Key))
                     .OrderBy(u => u.Key, StringComparer.Ordinal))
        {
            if (previous.FleetKeyByUnit.GetValueOrDefault(quiet.Key) is not { } fk || !fleetIndex.TryGetValue(fk, out var index)) continue;
            if (quiet.Members.Any(activeMembers.Contains)) continue;
            byKey[quiet.Key] = quiet;
            var fleet = fleets[index];
            var stayedSince = previous.JoinedUtc.GetValueOrDefault(quiet.Key, nowUtc);
            fleets[index] = fleet with
            {
                UnitKeys = fleet.UnitKeys.Append(quiet.Key).ToList(),
                JoinedUtc = new Dictionary<string, DateTime>(fleet.JoinedUtc) { [quiet.Key] = stayedSince }
            };
            keyByUnit[quiet.Key] = fk;
            joined[quiet.Key] = stayedSince;
        }

        // "Fighting alongside": other alliances on the same side of a fleet's mails.
        var hints = new Dictionary<(string, long), FleetAlliedHint>();
        var fleetOfUnit = keyByUnit;
        var fleetAlliance = fleets.ToDictionary(f => f.Key, f => f.UnitKeys.Select(k => byKey[k].AllianceId).Where(a => a is > 0)
            .GroupBy(a => a!.Value).OrderByDescending(g => g.Count()).Select(g => (long?)g.Key).FirstOrDefault());
        foreach (var fleet in fleets)
        {
            var own = fleetAlliance[fleet.Key];
            var members = fleet.UnitKeys.SelectMany(k => byKey[k].Members).ToHashSet();
            var counted = new Dictionary<long, List<(DateTime At, int Pilots)>>();
            foreach (var mail in mails.Where(m => nowUtc - m.TimestampUtc <= o.HintWindow))
            {
                var ours = mail.Attackers.Where(a => members.Contains(a.CharacterId)).ToList();
                if (ours.Count == 0) continue;
                var ourSide = own ?? ours.GroupBy(a => a.AllyKey).MaxBy(g => g.Count())!.Key;
                foreach (var other in mail.Attackers.Where(a => a.AllianceId is > 0 && a.AllianceId != ourSide).GroupBy(a => a.AllianceId!.Value))
                {
                    var pilots = other.Select(a => a.CharacterId).Distinct().Count();
                    if (pilots < 2) continue; // a single pilot is an outlier, however small the mail
                    if (pilots < o.HintPilots && pilots < o.HintSideShare * mail.Attackers.Count) continue;
                    if (other.All(a => IsArea(a, o, shipGroupOf, weaponGroupOf)) && IsMisfire(mail, other.Key, mails))
                        continue;
                    (counted.TryGetValue(other.Key, out var l) ? l : counted[other.Key] = []).Add((mail.TimestampUtc, pilots));
                }
            }

            foreach (var (alliance, list) in counted)
            {
                if (list.Count < o.HintMails || list.Max(x => x.At) - list.Min(x => x.At) < o.HintSpread) continue;
                hints[(fleet.Key, alliance)] = new FleetAlliedHint(alliance, list.Count, list.Max(x => x.Pilots), list.Min(x => x.At), list.Max(x => x.At));
            }

            // A hint lasts until its last supporting mail is HintWindow old.
            foreach (var ((fk, alliance), hint) in previous.Hints)
            {
                if (fk == fleet.Key && !hints.ContainsKey((fk, alliance)) && nowUtc - hint.LastUtc <= o.HintWindow)
                    hints[(fk, alliance)] = hint;
            }
        }

        fleets = fleets.Select(f => f with
        {
            AlliedHints = hints.Where(h => h.Key.Item1 == f.Key).Select(h => h.Value).OrderByDescending(h => h.Mails).ToList()
        }).ToList();

        // Keep pair state a while after the units went quiet, so a returning unit picks up where it was.
        foreach (var (key, kept) in previous.Pairs)
        {
            if (!pairStates.ContainsKey(key) && nowUtc - kept.UpdatedUtc < o.PairMemory) pairStates[key] = kept;
        }

        var next = new FleetLinkState
        {
            Pairs = pairStates,
            FleetKeyByUnit = fleetOfUnit,
            JoinedUtc = joined,
            Hints = hints
        };
        return new FleetLinkResult(fleets, scores, next);
    }

    /// <summary>One step of a pair's hysteresis.</summary>
    /// <param name="newVetoUtc">A veto seen this run that counts as a new one, or null.</param>
    public static FleetPairState Step(FleetPairState? before, double score, bool hardEvidence, bool vetoedNow, DateTime? newVetoUtc,
        DateTime nowUtc, FleetLinkOptions? options = null)
    {
        var o = options ?? FleetLinkOptions.Default;
        var wasMerged = before?.Status == FleetLinkStatus.Merged;
        var vetoes = (wasMerged ? before!.Vetoes : 0) + (newVetoUtc is null ? 0 : 1);
        var lastVeto = newVetoUtc ?? before?.LastVetoUtc;
        var below = score < o.StayMergedAbove || vetoedNow ? before?.BelowSinceUtc ?? nowUtc : (DateTime?)null;

        FleetLinkStatus status;
        if (wasMerged)
        {
            var lowTooLong = below is { } b && nowUtc - b >= o.StayMergedFor;
            status = lowTooLong || vetoes >= o.VetoesToSplit ? Classify(score, vetoedNow, o) : FleetLinkStatus.Merged;
        }
        else
        {
            status = !vetoedNow && score >= o.MergeAt && hardEvidence ? FleetLinkStatus.Merged : Classify(score, vetoedNow, o);
        }

        var merged = status == FleetLinkStatus.Merged;
        return new FleetPairState(
            status,
            merged ? (wasMerged ? before!.MergedSinceUtc : nowUtc) : null,
            merged ? below : null,
            merged ? vetoes : 0,
            lastVeto,
            score,
            nowUtc);
    }

    private static FleetLinkStatus Classify(double score, bool vetoed, FleetLinkOptions o) =>
        vetoed ? FleetLinkStatus.Separate : score >= o.PossibleAt ? FleetLinkStatus.Possible : FleetLinkStatus.Separate;

    private sealed record Context(FleetLinkOptions Options, DateTime Now, Func<long, long, int, int?> Distance,
        IReadOnlySet<(long System, long Side)> BigFights)
    {
        public double Decay(DateTime at) => Math.Pow(0.5, Math.Max(0, (Now - at).TotalMinutes) / Options.HalfLife.TotalMinutes);
    }

    private sealed record PairSignals(double Score, bool HardEvidence, IReadOnlyList<string> Reasons, string? Veto, DateTime VetoAtUtc, bool CrossAlliance);

    private static PairSignals Score(FleetUnit a, FleetUnit b,
        Dictionary<string, Dictionary<long, (DateTime At, long Side, long System)>> attacked,
        Dictionary<string, HashSet<long>> died, Context c)
    {
        var o = c.Options;
        var reasons = new List<(double Weight, string Text)>();
        var since = c.Now - o.ActiveWindow;
        var mailsA = attacked[a.Key];
        var mailsB = attacked[b.Key];

        // Veto: one of them died to the other.
        string? veto = null;
        var vetoAt = DateTime.MinValue;
        foreach (var (mail, at) in mailsA.Where(m => died[b.Key].Contains(m.Key)).Select(m => (m.Key, m.Value.At))
                     .Concat(mailsB.Where(m => died[a.Key].Contains(m.Key)).Select(m => (m.Key, m.Value.At))))
        {
            veto = $"on opposite sides of killmail {mail}";
            vetoAt = at > vetoAt ? at : vetoAt;
        }

        // Shared same-side killmails.
        var shared = mailsA.Where(m => mailsB.TryGetValue(m.Key, out var mb) && mb.Side == m.Value.Side).ToList();
        var sharedScore = Math.Min(o.SharedKillmailCap, shared.Sum(m => o.SharedKillmail * c.Decay(m.Value.At)));
        if (shared.Count > 0) reasons.Add((sharedScore, $"{shared.Count} shared killmail{(shared.Count == 1 ? "" : "s")}"));

        // Partial overlap: of one's recent mails, the share the other is also on (the better direction).
        double Share(Dictionary<long, (DateTime At, long Side, long System)> own, Dictionary<long, (DateTime At, long Side, long System)> other)
        {
            var recent = own.Where(m => c.Now - m.Value.At <= o.OverlapWindow).ToList();
            var total = recent.Sum(m => c.Decay(m.Value.At));
            return total <= 0 ? 0 : recent.Where(m => other.TryGetValue(m.Key, out var x) && x.Side == m.Value.Side).Sum(m => c.Decay(m.Value.At)) / total;
        }

        var overlap = Math.Max(Share(mailsA, mailsB), Share(mailsB, mailsA));
        var overlapScore = o.Overlap * overlap;
        if (overlap > 0) reasons.Add((overlapScore, $"on {overlap:P0} of each other's recent mails"));

        // Shared intel lines.
        var stopsA = a.Stops.Where(s => s.TimestampUtc >= since).OrderBy(s => s.TimestampUtc).ToList();
        var stopsB = b.Stops.Where(s => s.TimestampUtc >= since).OrderBy(s => s.TimestampUtc).ToList();
        var keysB = stopsB.Where(s => !s.IsKillmail).Select(s => s.ReportKey).ToHashSet();
        var lines = stopsA.Where(s => !s.IsKillmail && keysB.Contains(s.ReportKey)).DistinctBy(s => s.ReportKey).ToList();
        var intelScore = Math.Min(o.SharedIntelCap, lines.Sum(s => o.SharedIntel * c.Decay(s.TimestampUtc)));
        if (lines.Count > 0) reasons.Add((intelScore, $"{lines.Count} shared intel line{(lines.Count == 1 ? "" : "s")}"));

        // Same (or adjacent) system within a few minutes, not counting the reports they share; one window per stop of A.
        // Seen close in time but far apart vetoes the pair for now.
        double systemRaw = 0;
        var windows = 0;
        var bigFight = false;
        var reportKeysA = stopsA.Select(s => s.ReportKey).ToHashSet();
        var lastWindowAt = DateTime.MinValue;
        DateTime? lastTogether = shared.Count > 0 ? shared.Max(m => m.Value.At) : null;
        if (lines.Count > 0 && (lastTogether is null || lines.Max(l => l.TimestampUtc) > lastTogether)) lastTogether = lines.Max(l => l.TimestampUtc);
        var lastApart = DateTime.MinValue;
        foreach (var sa in stopsA)
        {
            double best = 0;
            foreach (var sb in stopsB)
            {
                var gap = (sb.TimestampUtc - sa.TimestampUtc).Duration();
                if (gap > o.SameSystemWindow || sb.ReportKey == sa.ReportKey) continue;
                if (sa.SystemId == sb.SystemId)
                {
                    best = 1;
                    if (lastTogether is null || Max(sa.TimestampUtc, sb.TimestampUtc) > lastTogether) lastTogether = Max(sa.TimestampUtc, sb.TimestampUtc);
                    if (IsBigFight(c, sa.SystemId, a, b)) bigFight = true;
                    continue;
                }

                var jumps = c.Distance(sa.SystemId, sb.SystemId, o.ApartJumps);
                if (jumps == 1) best = Math.Max(best, o.AdjacentShare);
                else if (jumps is null && gap <= o.ApartWindow) lastApart = Max(lastApart, Max(sa.TimestampUtc, sb.TimestampUtc));
            }

            if (best > 0 && sa.TimestampUtc - lastWindowAt >= o.SameSystemWindow)
            {
                systemRaw += o.SameSystem * best * c.Decay(sa.TimestampUtc);
                windows++;
                lastWindowAt = sa.TimestampUtc;
            }
        }

        // Their latest positions in a big fight count too (one fight, many mails, not all of them carrying both).
        if (stopsA.Count > 0 && stopsB.Count > 0 && stopsA[^1].SystemId == stopsB[^1].SystemId && IsBigFight(c, stopsA[^1].SystemId, a, b))
            bigFight = true;

        if (veto is null && lastApart > DateTime.MinValue && (lastTogether is null || lastApart > lastTogether))
        {
            veto = "seen too far apart at the same time";
            vetoAt = lastApart;
        }

        var multiplier = bigFight ? o.BigFightMultiplier : 1;
        var systemScore = Math.Min(o.SameSystemCap, systemRaw) * multiplier;
        if (windows > 0) reasons.Add((systemScore, $"same place {windows}×{(bigFight ? " (big fight)" : "")}"));

        // The same last few stops, in order, close in time.
        double pathScore = 0;
        var pathA = Path(stopsA, o.PathStops);
        var pathB = Path(stopsB, o.PathStops);
        if (pathA.Count == o.PathStops && pathB.Count == o.PathStops
            && pathA.Zip(pathB).All(x => x.First.SystemId == x.Second.SystemId && (x.First.TimestampUtc - x.Second.TimestampUtc).Duration() <= o.PathWindow))
        {
            pathScore = o.SamePath * c.Decay(Max(pathA[^1].TimestampUtc, pathB[^1].TimestampUtc));
            reasons.Add((pathScore, $"same last {o.PathStops} stops"));
        }

        // Affiliation.
        var sameAlliance = a.AllianceId is > 0 && a.AllianceId == b.AllianceId;
        var differentAlliance = a.AllianceId is > 0 && b.AllianceId is > 0 && a.AllianceId != b.AllianceId;
        double affiliation = 0;
        if (a.CorporationId is > 0 && a.CorporationId == b.CorporationId) affiliation = o.SameCorporation;
        else if (sameAlliance) affiliation = o.SameAlliance;
        affiliation *= multiplier;
        if (affiliation > 0) reasons.Add((affiliation, a.CorporationId is > 0 && a.CorporationId == b.CorporationId ? "same corporation" : "same alliance"));

        var hard = shared.Count > 0 || lines.Count > 0;
        var score = sharedScore + overlapScore + intelScore + systemScore + pathScore + affiliation;
        if (!hard && !bigFight && pathScore == 0) score = Math.Min(score, o.CircumstantialCap);
        if (differentAlliance) score = Math.Min(score, o.CrossAllianceCap);
        score = Math.Round(Math.Clamp(score, 0, 1), 3);
        if (differentAlliance) reasons.Add((0, "different alliances"));

        return new PairSignals(score, hard, reasons.OrderByDescending(r => r.Weight).Select(r => r.Text).ToList(), veto, vetoAt, differentAlliance);
    }

    private static DateTime Max(DateTime x, DateTime y) => x > y ? x : y;

    private static bool IsFriendlyFire(FleetKillmailPilot attacker, FleetKillmailPilot victim, IReadOnlyDictionary<long, string> unitOf) =>
        attacker.CharacterId != victim.CharacterId
        && (FriendlyFire.SameSide(attacker.AllianceId, attacker.CorporationId, victim.AllianceId, victim.CorporationId)
            || (unitOf.TryGetValue(attacker.CharacterId, out var au) && unitOf.TryGetValue(victim.CharacterId, out var vu) && au == vu));

    /// <summary>The last <paramref name="count"/> distinct-system stops, oldest first.</summary>
    private static List<FleetStop> Path(List<FleetStop> stops, int count)
    {
        var path = new List<FleetStop>();
        foreach (var s in stops)
        {
            if (path.Count > 0 && path[^1].SystemId == s.SystemId) path[^1] = s;
            else path.Add(s);
        }

        return path.Skip(Math.Max(0, path.Count - count)).ToList();
    }

    private static bool IsBigFight(Context c, long system, FleetUnit a, FleetUnit b) =>
        c.BigFights.Any(f => f.System == system && (a.AllianceId is null || f.Side == a.AllianceId || b.AllianceId is null || f.Side == b.AllianceId));

    /// <summary>Systems (and sides) with <see cref="FleetLinkOptions.BigFightAttackers"/>+ attackers of one side on mails within the window.</summary>
    private static HashSet<(long System, long Side)> BigFights(IReadOnlyList<FleetKillmail> mails, FleetLinkOptions o)
    {
        var result = new HashSet<(long, long)>();
        foreach (var bySystem in mails.GroupBy(m => m.SystemId))
        {
            var list = bySystem.OrderBy(m => m.TimestampUtc).ToList();
            for (var i = 0; i < list.Count; i++)
            {
                var window = list.Where(m => m.TimestampUtc <= list[i].TimestampUtc && list[i].TimestampUtc - m.TimestampUtc <= o.BigFightWindow);
                foreach (var side in window.SelectMany(m => m.Attackers).GroupBy(a => a.AllyKey))
                {
                    if (side.Select(a => a.CharacterId).Distinct().Count() >= o.BigFightAttackers) result.Add((bySystem.Key, side.Key));
                }
            }
        }

        return result;
    }

    private static bool IsArea(FleetKillmailPilot p, FleetLinkOptions o, Func<int, int?>? shipGroupOf, Func<int, int?>? weaponGroupOf) =>
        (p.ShipTypeId is { } ship && shipGroupOf?.Invoke(ship) is { } g && o.AreaShipGroups.Contains(g))
        || (p.WeaponTypeId is { } weapon && weaponGroupOf?.Invoke(weapon) is { } w && o.AreaWeaponGroups.Contains(w));

    /// <summary>
    /// An area weapon landing on a kill of its own alliance, or of an alliance it has fought alongside on another mail, is a
    /// misfire, not a third party joining the fight.
    /// </summary>
    private static bool IsMisfire(FleetKillmail mail, long alliance, IReadOnlyList<FleetKillmail> mails)
    {
        if (mail.Victim?.AllianceId is not { } victim) return false;
        if (victim == alliance) return true;
        return mails.Any(m => m.KillmailId != mail.KillmailId && m.Attackers.Any(a => a.AllianceId == alliance) && m.Attackers.Any(a => a.AllianceId == victim));
    }

    private sealed class UnionFind
    {
        private readonly Dictionary<string, string> _parent = [];
        private readonly Dictionary<string, List<string>> _members = [];

        public UnionFind(IEnumerable<string> keys)
        {
            foreach (var k in keys)
            {
                _parent[k] = k;
                _members[k] = [k];
            }
        }

        public string Find(string k)
        {
            while (_parent[k] != k) k = _parent[k] = _parent[_parent[k]];
            return k;
        }

        public IReadOnlyList<string> Members(string root) => _members[root];

        public string Union(string ra, string rb)
        {
            if (_members[ra].Count < _members[rb].Count) (ra, rb) = (rb, ra);
            _parent[rb] = ra;
            _members[ra].AddRange(_members[rb]);
            _members.Remove(rb);
            return ra;
        }
    }
}
