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
    /// <summary>Command ships (fleet boosters; often the FC in small gangs).</summary>
    public const int CommandShip = 540;
    /// <summary>Flag cruisers: the Monitor, flown only by fleet commanders.</summary>
    public const int FlagCruiser = 1972;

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

    /// <summary>
    /// Hull class for a fleet's composition line ("Logistics", "Cruisers", ...); null for pods and shuttles, which say
    /// nothing about the fleet. Logistics, command and capital hulls get their own class: they matter most.
    /// </summary>
    public static string? ClassName(int? groupId) => groupId switch
    {
        null => "Unknown",
        Capsule or Shuttle => null,
        832 or 1527 => "Logistics",
        CommandShip or 1534 or FlagCruiser => "Command",
        Titan or Dreadnought or Carrier or Supercarrier or ForceAuxiliary or LancerDreadnought => "Capitals",
        BlackOps => "Black Ops",
        Frigate or AssaultFrigate or CovertOps or Interceptor or StealthBomber or 893 or 237 => "Frigates",
        Destroyer or Interdictor or TacticalDestroyer => "Destroyers",
        Cruiser or HeavyAssaultCruiser or ForceRecon or CombatRecon or StrategicCruiser or HeavyInterdictor => "Cruisers",
        Battlecruiser or AttackBattlecruiser => "Battlecruisers",
        27 or 900 => "Battleships",
        _ when IsMiningShip(null, groupId) => "Mining",
        Industrial or DeepSpaceTransport or Freighter or JumpFreighter or BlockadeRunner => "Industrials",
        _ => "Other"
    };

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

    /// <summary>The CONCORD Marshal sits in the Black Ops group but can't bridge a drop; it's flown as a brawler.</summary>
    public const int MarshalTypeId = 44996;

    /// <summary>A Black Ops hull that can actually bridge a hot drop.</summary>
    public static bool IsDropBlackOps(int? typeId, int? groupId) => groupId == BlackOps && typeId != MarshalTypeId;

    /// <summary>Structure groups: Upwell (category 65), POS control towers, customs offices / skyhooks.</summary>
    public static readonly IReadOnlySet<int> StructureGroups = new HashSet<int>
    {
        1404, 1405, 1406, 1407, 1408, 1409, 1410, 1657, 1876, 1924, 2015, 2016, 2017, 4644, 4744, 5198, 365, 1025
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
        var strength = new Dictionary<ThreatArchetype, double>();
        void Tag(ThreatArchetype archetype, int supporting, double share, string signal)
        {
            archetypes |= archetype;
            strength[archetype] = StrengthFor(supporting, share);
            signals.Add(signal);
        }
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

        // ---- black ops / hot drops: judged on the hull the pilot flew, not on who else was on the mail
        bool DropBlackOps(KillmailSummary k) => EveShipGroups.IsDropBlackOps(k.PilotShipTypeId, k.PilotShipGroupId);
        bool DropHull(KillmailSummary k) => DropBlackOps(k)
            || (k.PilotShipGroupId is { } g && g != EveShipGroups.BlackOps && EveShipGroups.CovertHulls.Contains(g));
        bool InCapital(KillmailSummary k) => k.PilotShipGroupId is { } g && EveShipGroups.Capitals.Contains(g);

        var dropKills = kills.Where(k => DropHull(k) && (k.BlackOpsAttackers > 0 || DropBlackOps(k))).ToList();
        var alongsideBlops = kills.Count(k => k.BlackOpsAttackers > 0 && !DropHull(k));
        var capitalKills = kills.Count(k => k.CapitalAttackers > 0 && !k.VictimIsStructure && !InCapital(k));
        var blopsShare = kills.Count == 0 ? 0 : (double)dropKills.Count / kills.Count;
        var capitalShare = kills.Count == 0 ? 0 : (double)capitalKills / kills.Count;
        var blopsMails = killmails.Count(DropBlackOps);
        var flewBlops = killmails.Count == 0 ? 0 : (double)blopsMails / killmails.Count;
        var flewCapital = GroupShare(EveShipGroups.Capitals.Contains);
        var flewCovert = GroupShare(EveShipGroups.CovertHulls.Contains);
        var windowText = windowDays > 0 ? $" ({windowDays}d)" : string.Empty;

        var cynoSeen = losses.Any(l => l.VictimFitCyno || l.VictimFitCovertCyno);
        var covertCynoSeen = losses.Any(l => l.VictimFitCovertCyno);

        if (flewBlops >= 0.1 || blopsMails >= 2)
        {
            Tag(ThreatArchetype.BlackOps, blopsMails, flewBlops, $"Black Ops: flew one on {blopsMails} of {killmails.Count} recent killmails{windowText}");
        }

        if ((dropKills.Count >= 3 && blopsShare >= 0.2) || (covertCynoSeen && dropKills.Count >= 1))
        {
            var hulls = string.Join(" / ", dropKills.Select(k => HullName(k.PilotShipGroupId)).Distinct());
            Tag(ThreatArchetype.HotDropper, dropKills.Count + (covertCynoSeen ? 2 : 0), blopsShare,
                $"Hot dropper: {dropKills.Count} of {kills.Count} kills{windowText} in {hulls} with Black Ops on the mail");
        }
        else if (capitalKills >= 3 && capitalShare >= 0.2 && cynoSeen && flewCapital < 0.5)
        {
            Tag(ThreatArchetype.HotDropper, capitalKills, capitalShare,
                $"Hot dropper: lost a cyno-fitted ship, and {capitalKills} of {kills.Count} kills{windowText} had capitals on the mail");
        }
        else if (capitalKills >= 3 && capitalShare >= 0.2 && flewCapital < 0.5)
        {
            Tag(ThreatArchetype.CapitalSupport, capitalKills, capitalShare,
                $"Fights with capital support: {capitalKills} of {kills.Count} kills{windowText} (no cyno seen)");
        }

        if (alongsideBlops >= 2 && (archetypes & ThreatArchetype.HotDropper) == 0)
        {
            signals.Add($"{alongsideBlops} kills alongside Black Ops, but not in a drop hull");
        }

        if (flewCapital >= 0.1)
        {
            Tag(ThreatArchetype.Capital, pilotGroups.Count(EveShipGroups.Capitals.Contains), flewCapital, "Flies capitals");
        }

        if (cynoSeen)
        {
            signals.Add(covertCynoSeen ? "Lost a ship with a covert cyno fitted" : "Lost a ship with a cyno fitted");
        }

        // ---- covert hunter
        if (flewCovert >= 0.3 && (medianGang ?? 99) <= 6 && kills.Count >= 3)
        {
            Tag(ThreatArchetype.Hunter, pilotGroups.Count(EveShipGroups.CovertHulls.Contains), flewCovert,
                $"Covert hunter: {flewCovert:P0} of recent killmails in covert hulls, gangs of ~{medianGang:0}");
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
            Tag(ThreatArchetype.CynoAlt, covertCynoSeen ? 6 : 4, 0, "Cyno alt: lost a cyno-fitted ship on a young or low-kill character");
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
            Tag(ThreatArchetype.Ganker, kills.Count, highsecShare, $"Ganker: {highsecShare:P0} of kills in highsec, mostly destroyers");
        }

        // ---- mining hunter: a real share of recent kills are mining ships
        var miningKills = kills.Count(k => IsMiningKill(k));
        if (miningKills >= 3 && kills.Count > 0 && (double)miningKills / kills.Count >= 0.3)
        {
            Tag(ThreatArchetype.MiningHunter, miningKills, (double)miningKills / kills.Count,
                $"Hunts miners: {miningKills} of {kills.Count} recent kills{windowText} were mining ships");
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
            Strength = strength,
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

    /// <summary>How solid a tag is: 3 supporting mails give 0.6, 6 or more 1.0; dominant behaviour adds 0.1.</summary>
    public static double StrengthFor(int supporting, double share)
    {
        var count = supporting switch { >= 6 => 1.0, 5 => 0.85, 4 => 0.75, 3 => 0.6, _ => 0.5 };
        return Math.Min(1.0, count + (share >= 0.5 ? 0.1 : 0));
    }

    private static string HullName(int? groupId) => groupId switch
    {
        EveShipGroups.BlackOps => "Black Ops",
        EveShipGroups.ForceRecon => "Force Recon",
        EveShipGroups.CovertOps => "Covert Ops",
        EveShipGroups.StealthBomber => "bombers",
        EveShipGroups.StrategicCruiser => "T3 cruisers",
        _ => "covert hulls"
    };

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
        ThreatArchetype.CapitalSupport => "Capital support",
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
            ThreatArchetype.Pve, ThreatArchetype.NewCharacter, ThreatArchetype.Inactive, ThreatArchetype.CapitalSupport
        ];
        return order.Where(a => (flags & a) != 0).ToList();
    }
}
