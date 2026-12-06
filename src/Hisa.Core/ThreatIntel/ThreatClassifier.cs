using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>EVE inventory group ids for ship hulls the classifier cares about.</summary>
public static class EveShipGroups
{
    public const int Titan = 30;
    public const int Frigate = 25;
    public const int Cruiser = 26;
    public const int Destroyer = 420;
    public const int Battlecruiser = 419;
    public const int AssaultFrigate = 324;
    public const int HeavyAssaultCruiser = 358;
    public const int Dreadnought = 485;
    public const int Interdictor = 541;
    public const int Carrier = 547;
    public const int Supercarrier = 659;
    public const int CovertOps = 830;
    public const int Interceptor = 831;
    public const int ForceRecon = 833;
    public const int StealthBomber = 834;
    public const int HeavyInterdictor = 894;
    public const int BlackOps = 898;
    public const int CombatRecon = 906;
    public const int StrategicCruiser = 963;
    public const int AttackBattlecruiser = 1201;
    public const int ExpeditionFrigate = 1283;
    public const int TacticalDestroyer = 1305;
    public const int ForceAuxiliary = 1538;
    public const int LancerDreadnought = 4594;

    public const int Capsule = 29;
    public const int Shuttle = 31;
    public const int MiningBarge = 463;
    public const int Exhumer = 543;
    public const int CapitalIndustrial = 883;
    public const int IndustrialCommand = 941;
    public const int ExpeditionCommand = 4902;
    public const int Industrial = 28;
    public const int DeepSpaceTransport = 380;
    public const int Freighter = 513;
    public const int JumpFreighter = 902;
    public const int BlockadeRunner = 1202;

    /// <summary>Mining hulls by group: barges, exhumers, expedition frigates, Orca/Porpoise/Rorqual.</summary>
    public static readonly IReadOnlySet<int> MiningHulls = new HashSet<int>
    {
        MiningBarge, Exhumer, ExpeditionFrigate, IndustrialCommand, CapitalIndustrial, ExpeditionCommand
    };

    /// <summary>Mining ships whose group is shared with combat hulls (Venture, Pioneer), matched by type.</summary>
    public static readonly IReadOnlySet<int> MiningTypeIds = new HashSet<int> { 32880, 89240, 95192 };

    public static bool IsMiningShip(int? typeId, int? groupId) =>
        (groupId is { } g && MiningHulls.Contains(g)) || (typeId is { } t && MiningTypeIds.Contains(t));

    /// <summary>
    /// Hulls a pilot almost never lights a cyno from: pods and shuttles can't fit one, and these combat hulls are
    /// rarely fitted with one. Seeing a known dropper confirmed in one means they are not the cyno right now.
    /// </summary>
    public static readonly IReadOnlySet<int> CynoUnlikelyHulls = new HashSet<int>
    {
        Capsule, Shuttle, Interceptor, AssaultFrigate, TacticalDestroyer, Interdictor, HeavyAssaultCruiser
    };

    /// <summary>Hulls that can't hurt anyone right now: pods, shuttles, mining ships and haulers.</summary>
    public static readonly IReadOnlySet<int> HarmlessHulls = new HashSet<int>
    {
        Capsule, Shuttle, MiningBarge, Exhumer, ExpeditionFrigate, IndustrialCommand, CapitalIndustrial, ExpeditionCommand,
        Industrial, DeepSpaceTransport, Freighter, JumpFreighter, BlockadeRunner
    };

    public static readonly IReadOnlySet<int> Capitals = new HashSet<int>
    {
        Titan, Dreadnought, Carrier, Supercarrier, ForceAuxiliary, LancerDreadnought
    };

    /// <summary>Hulls that can fit a covert cyno or are used to light drops for black ops.</summary>
    public static readonly IReadOnlySet<int> CovertHulls = new HashSet<int>
    {
        CovertOps, StealthBomber, ForceRecon, BlackOps, StrategicCruiser
    };

    /// <summary>Fast, kiting hulls typical of nano gangs.</summary>
    public static readonly IReadOnlySet<int> NanoHulls = new HashSet<int>
    {
        Interceptor, TacticalDestroyer, StrategicCruiser, HeavyAssaultCruiser, AttackBattlecruiser,
        AssaultFrigate, CombatRecon, Interdictor
    };
}

/// <summary>
/// Turns killboard data into archetype flags. Pure logic: every input comes from the caller so it is testable.
/// </summary>
public static class ThreatClassifier
{
    private static readonly TimeSpan NewCharacterAge = TimeSpan.FromDays(30);
    private static readonly TimeSpan YoungCharacterAge = TimeSpan.FromDays(180);
    /// <summary>Behaviour tags come from this many days of killmails...</summary>
    public const int EvidenceDays = 14;
    /// <summary>...widened to this when the short window has too little to go on.</summary>
    public const int WideEvidenceDays = 30;
    public const int MinEvidenceKillmails = 5;

    /// <summary>The killmails recent enough to judge behaviour: 14 days, or 30 when fewer than 5 fall in 14 days.</summary>
    public static (IReadOnlyList<KillmailSummary> Killmails, int WindowDays) RecentEvidence(
        IReadOnlyList<KillmailSummary> killmails, DateTime nowUtc)
    {
        if (killmails.Count == 0) return ([], 0);
        var shortWindow = killmails.Where(k => nowUtc - k.TimeUtc <= TimeSpan.FromDays(EvidenceDays)).ToList();
        if (shortWindow.Count >= MinEvidenceKillmails) return (shortWindow, EvidenceDays);
        return (killmails.Where(k => nowUtc - k.TimeUtc <= TimeSpan.FromDays(WideEvidenceDays)).ToList(), WideEvidenceDays);
    }

    public static ThreatClassification Classify(
        ZkillCharacterStats? stats,
        IReadOnlyList<ZkillKillmailRef> killmailRefs,
        IReadOnlyList<KillmailSummary> killmails,
        CharacterPublicInfo? character,
        Func<long, int?> shipGroupOfType,
        DateTime nowUtc)
    {
        var archetypes = ThreatArchetype.None;
        var signals = new List<string>();
        // Only recent killmails say what they do now; old ones and zKill's all-time aggregates don't.
        var deep = killmails.Count > 0;
        (killmails, var windowDays) = RecentEvidence(killmails, nowUtc);
        if (deep)
        {
            var recentIds = killmails.Select(k => k.KillmailId).ToHashSet();
            killmailRefs = killmailRefs.Where(r => recentIds.Contains(r.KillmailId)).ToList();
        }

        var kills = killmails.Where(k => !k.IsLoss).ToList();
        var losses = killmails.Where(k => k.IsLoss).ToList();
        var killRefs = killmailRefs.Where(k => !k.IsLoss).ToList();

        // ---- gang size
        double? soloRatio = null;
        if (stats is { ShipsDestroyed: > 0 })
        {
            soloRatio = (double)stats.SoloKills / stats.ShipsDestroyed;
        }
        else if (killRefs.Count > 0)
        {
            soloRatio = (double)killRefs.Count(k => k.Solo) / killRefs.Count;
        }

        var gangSizes = kills.Count > 0
            ? kills.Select(k => (double)Math.Max(1, k.AttackerCount)).ToList()
            : killRefs.Select(k => (double?)GangSizeFromLabels(k.Labels)).Where(x => x.HasValue).Select(x => x!.Value).ToList();
        double? medianGang = gangSizes.Count > 0 ? Median(gangSizes) : null;

        // ---- hulls the pilot flies, from recent killmails only (zKill's all-time top ships are too stale to tag on)
        var pilotGroups = new List<int>();
        foreach (var km in killmails)
        {
            if (km.PilotShipGroupId is { } g) pilotGroups.Add(g);
        }

        double GroupShare(Func<int, bool> predicate) =>
            pilotGroups.Count == 0 ? 0 : (double)pilotGroups.Count(predicate) / pilotGroups.Count;

        var totalKills = stats?.ShipsDestroyed ?? kills.Count;
        if (soloRatio is >= 0.35 && totalKills >= 5)
        {
            archetypes |= ThreatArchetype.Solo;
            signals.Add($"{soloRatio:P0} of kills are solo");
        }

        if (medianGang is { } gang && totalKills >= 3)
        {
            if (gang >= 30)
            {
                archetypes |= ThreatArchetype.LargeFleet;
                signals.Add($"Typical gang ~{gang:0} pilots (large fleet)");
            }
            else if (gang > 10)
            {
                archetypes |= ThreatArchetype.MediumGang;
                signals.Add($"Typical gang ~{gang:0} pilots");
            }
            else if (gang >= 2 && (soloRatio ?? 0) < 0.6)
            {
                archetypes |= ThreatArchetype.SmallGang;
                signals.Add($"Typical gang ~{gang:0} pilots (small gang)");
            }
        }

        if ((archetypes & (ThreatArchetype.SmallGang | ThreatArchetype.MediumGang | ThreatArchetype.Solo)) != 0
            && GroupShare(EveShipGroups.NanoHulls.Contains) >= 0.5)
        {
            archetypes |= ThreatArchetype.NanoGang;
            signals.Add("Mostly flies fast kiting hulls");
        }

        // ---- black ops / hot drops
        var blopsDropKills = kills.Count(k => k.AttackerShipGroupIds.Contains(EveShipGroups.BlackOps));
        var capitalDropKills = kills.Count(k => k.AttackerShipGroupIds.Any(EveShipGroups.Capitals.Contains));
        var blopsShare = kills.Count == 0 ? 0 : (double)blopsDropKills / kills.Count;
        var capitalShare = kills.Count == 0 ? 0 : (double)capitalDropKills / kills.Count;
        var flewBlops = GroupShare(g => g == EveShipGroups.BlackOps);
        var flewCapital = GroupShare(EveShipGroups.Capitals.Contains);
        var flewCovert = GroupShare(EveShipGroups.CovertHulls.Contains);

        var cynoSeen = losses.Any(l => l.VictimFitCyno || l.VictimFitCovertCyno);
        var covertCynoSeen = losses.Any(l => l.VictimFitCovertCyno);

        if (flewBlops >= 0.1 || pilotGroups.Count(g => g == EveShipGroups.BlackOps) >= 2)
        {
            archetypes |= ThreatArchetype.BlackOps;
            signals.Add("Flies Black Ops battleships");
        }

        if ((blopsDropKills >= 3 && blopsShare >= 0.2) || (covertCynoSeen && blopsDropKills >= 1))
        {
            archetypes |= ThreatArchetype.HotDropper;
            signals.Add($"{blopsShare:P0} of recent kills had Black Ops on the mail");
        }
        else if (capitalDropKills >= 3 && capitalShare >= 0.2 && flewCapital < 0.5)
        {
            archetypes |= ThreatArchetype.HotDropper;
            signals.Add($"{capitalShare:P0} of recent kills had capitals on the mail");
        }

        if (flewCapital >= 0.1)
        {
            archetypes |= ThreatArchetype.Capital;
            signals.Add("Flies capitals");
        }

        if (cynoSeen)
        {
            signals.Add(covertCynoSeen ? "Lost a ship with a covert cyno fitted" : "Lost a ship with a cyno fitted");
        }

        // ---- covert hunter
        if (flewCovert >= 0.3 && (medianGang ?? 99) <= 6 && kills.Count >= 3)
        {
            archetypes |= ThreatArchetype.Hunter;
            signals.Add("Hunts in covert hulls");
        }

        // ---- character shape
        var age = character?.BirthdayUtc is { } birthday ? nowUtc - birthday : (TimeSpan?)null;
        if (age is { } a && a < NewCharacterAge)
        {
            archetypes |= ThreatArchetype.NewCharacter;
            signals.Add($"Character is {Math.Max(0, (int)a.TotalDays)} days old");
        }

        if (cynoSeen && (age is { } young && young < YoungCharacterAge || totalKills < 10
            || character?.InNpcCorporation == true))
        {
            archetypes |= ThreatArchetype.CynoAlt;
            signals.Add("Looks like a cyno alt");
        }

        // ---- explorer / pve
        var explorerLosses = losses.Count(l => l.VictimFitExploration);
        if (explorerLosses > 0 && (totalKills < 10 || (stats?.DangerRatio ?? 0) < 30) && !cynoSeen)
        {
            archetypes |= ThreatArchetype.Explorer;
            signals.Add("Losses are exploration fits");
        }

        if (stats is { } s && s.ShipsLost >= 5 && s.ShipsLost > s.ShipsDestroyed * 2 && s.DangerRatio < 25
            && (archetypes & ThreatArchetype.Explorer) == 0)
        {
            archetypes |= ThreatArchetype.Pve;
            signals.Add("Mostly losses, little PvP");
        }

        // ---- ganker: highsec kills in destroyers
        var highsecShare = killRefs.Count == 0
            ? 0
            : (double)killRefs.Count(k => k.Labels.Contains("loc:highsec")) / killRefs.Count;
        if (highsecShare >= 0.5 && GroupShare(g => g == EveShipGroups.Destroyer) >= 0.4 && kills.Count >= 5)
        {
            archetypes |= ThreatArchetype.Ganker;
            signals.Add("Highsec ganking pattern");
        }

        // ---- mining hunter: a real share of recent kills are mining ships
        var miningKills = kills.Count(k => IsMiningKill(k));
        if (miningKills >= 3 && kills.Count > 0 && (double)miningKills / kills.Count >= 0.3)
        {
            archetypes |= ThreatArchetype.MiningHunter;
            signals.Add($"{miningKills} of {kills.Count} recent kills were mining ships");
        }

        // ---- inactive
        if (stats is not null && stats.HasData && stats.ActivePvpKills == 0 && stats.KillsLast90Days == 0)
        {
            archetypes |= ThreatArchetype.Inactive;
            signals.Add("No kills in the last 90 days");
        }

        return new ThreatClassification
        {
            Archetypes = archetypes,
            SoloRatio = soloRatio,
            MedianGangSize = medianGang,
            CynoFitSeen = cynoSeen,
            CovertCynoFitSeen = covertCynoSeen,
            BlackOpsDropShare = blopsShare,
            CapitalDropShare = capitalShare,
            EvidenceWindowDays = windowDays,
            EvidenceKillmails = killmails.Count,
            Signals = signals
        };
    }

    /// <summary>zKill labels attacker counts as "#:1", "#:2+", "#:5+", "#:10+", "#:25+", "#:50+", "#:100+", "#:1000+".</summary>
    public static int? GangSizeFromLabels(IReadOnlyList<string> labels)
    {
        int? best = null;
        foreach (var label in labels)
        {
            if (!label.StartsWith("#:", StringComparison.Ordinal)) continue;
            var digits = label[2..].TrimEnd('+');
            if (int.TryParse(digits, out var value) && (best is null || value > best))
            {
                best = value;
            }
        }

        return best;
    }

    private static bool IsMiningKill(KillmailSummary k) => EveShipGroups.IsMiningShip(k.VictimShipTypeId, k.VictimShipGroupId);

    private static double Median(List<double> values)
    {
        values.Sort();
        var mid = values.Count / 2;
        return values.Count % 2 == 0 ? (values[mid - 1] + values[mid]) / 2 : values[mid];
    }

    public static string Describe(ThreatArchetype archetype) => archetype switch
    {
        ThreatArchetype.Solo => "Solo",
        ThreatArchetype.SmallGang => "Small gang",
        ThreatArchetype.NanoGang => "Nano gang",
        ThreatArchetype.MediumGang => "Mid gang",
        ThreatArchetype.LargeFleet => "Large fleet",
        ThreatArchetype.HotDropper => "Hot dropper",
        ThreatArchetype.BlackOps => "Black Ops",
        ThreatArchetype.CynoAlt => "Cyno alt",
        ThreatArchetype.Explorer => "Explorer",
        ThreatArchetype.Hunter => "Covert hunter",
        ThreatArchetype.Capital => "Capitals",
        ThreatArchetype.Ganker => "Ganker",
        ThreatArchetype.Pve => "PvE",
        ThreatArchetype.Inactive => "Inactive",
        ThreatArchetype.NewCharacter => "New char",
        ThreatArchetype.MiningHunter => "Hunts miners",
        _ => archetype.ToString()
    };

    /// <summary>Behaviour tags worth showing. Gang sizes and killboard-only capitals stay internal.</summary>
    public const ThreatArchetype DisplayArchetypes = ThreatArchetype.HotDropper | ThreatArchetype.BlackOps | ThreatArchetype.CynoAlt
        | ThreatArchetype.Explorer | ThreatArchetype.Hunter | ThreatArchetype.MiningHunter | ThreatArchetype.Ganker
        | ThreatArchetype.NewCharacter | ThreatArchetype.Pve | ThreatArchetype.Inactive;

    /// <summary>The tags to show, most dangerous first.</summary>
    public static IReadOnlyList<ThreatArchetype> Visible(ThreatArchetype flags) => Ordered(flags & DisplayArchetypes);

    /// <summary>Archetypes in display order (most dangerous first).</summary>
    public static IReadOnlyList<ThreatArchetype> Ordered(ThreatArchetype flags)
    {
        ThreatArchetype[] order =
        [
            ThreatArchetype.HotDropper, ThreatArchetype.BlackOps, ThreatArchetype.Capital, ThreatArchetype.CynoAlt,
            ThreatArchetype.Hunter, ThreatArchetype.MiningHunter, ThreatArchetype.NanoGang, ThreatArchetype.Solo, ThreatArchetype.SmallGang,
            ThreatArchetype.MediumGang, ThreatArchetype.LargeFleet, ThreatArchetype.Ganker, ThreatArchetype.Explorer,
            ThreatArchetype.Pve, ThreatArchetype.NewCharacter, ThreatArchetype.Inactive
        ];
        return order.Where(a => (flags & a) != 0).ToList();
    }
}
