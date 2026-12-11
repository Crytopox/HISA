using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Killboard inputs for the capability part of the score.</summary>
public sealed record ThreatScoreInput(
    ZkillCharacterStats? Stats,
    ThreatClassification Classification,
    bool DeepAnalysisComplete,
    int DeepKillmailCount,
    IReadOnlyList<DateTime> RecentKillTimesUtc,
    DateTime NowUtc,
    DateTime? LastKillUtc = null);

/// <summary>What live intel and killmails currently say about a pilot (or group).</summary>
public sealed record ThreatSituation
{
    public static ThreatSituation None { get; } = new();

    /// <summary>Largest group size seen with them recently (reported "+N", killmail attackers, inferred group).</summary>
    public int ObservedGroupSize { get; init; } = 1;
    /// <summary>Where <see cref="ObservedGroupSize"/> came from, in words, for the UI.</summary>
    public string SizeSource { get; init; } = string.Empty;
    /// <summary>The group size is backed by a killmail or by two independent reports.</summary>
    public bool GroupCorroborated { get; init; }
    /// <summary>Distinct reporters plus killmails in the recent window.</summary>
    public int IndependentReports { get; init; }
    public bool SeenOnKillmail { get; init; }
    /// <summary>Recent confirmed sightings that showed them alone or with one other pilot.</summary>
    public int AloneSightings { get; init; }
    /// <summary>Recent confirmed sightings with three or more pilots.</summary>
    public int GroupSightings { get; init; }
    /// <summary>Ship group of the last hull they were confirmed in (intel ship or killmail).</summary>
    public int? ConfirmedShipGroupId { get; init; }
    /// <summary>Kills on tracked killmails in the last 3h (complements the killboard list).</summary>
    public int ObservedKillsLast3Hours { get; init; }
    public ThreatWatchEntry? Watch { get; init; }
    public CynoSuspicion? CynoSuspect { get; init; }
    /// <summary>How fresh the group-size evidence is: 1 within 30 min, fading to 0 at 2h.</summary>
    public double SizeFreshness { get; init; } = 1;
    /// <summary>Minutes since they were last seen (drives the decay of the "right now" part).</summary>
    public double LastSeenMinutes { get; init; }
    /// <summary>Largest gang they were seen with earlier today (shown for context, never scored).</summary>
    public int HistoricGroupSize { get; init; }
    public double? HistoricGroupHoursAgo { get; init; }
    /// <summary>Sitting in one system (gate camp) rather than passing through.</summary>
    public CampInfo? Camp { get; init; }
    /// <summary>Name of the confirmed current hull, for the reason text.</summary>
    public string? ConfirmedShipName { get; init; }
    /// <summary>Black Ops or capital hulls seen with them (or their group) in the last 2h.</summary>
    public bool BigGunsSeen { get; init; }
}

/// <summary>
/// Explainable 0–100 threat score in two layers. <see cref="Compute"/> scores what the pilot is capable of from the
/// killboard (0–40). <see cref="ApplySituation"/> adds what is being seen right now and caps the result, so scores
/// near 100 are reserved for confirmed, dangerous groups rather than a scary killboard alone.
/// </summary>
public static class ThreatScoreCalculator
{
    public const int CapabilityMax = 40;
    private const int UnconfirmedCap = 60;
    private const int SoloCap = 45;
    private const int SmallGangCap = 55;
    private const int SmallGangUnconfirmedCap = 50;
    private const int HarmlessHullCap = 25;
    private const int FleetPilotAlonePenalty = 8;
    private const int MaxLastSeenDecay = 15;
    private const int DropperAloneFloor = 55;
    private const int DropperAloneCap = 70;
    private const int BigGunsBonus = 14;
    private const int DropperWithFleetBonus = 5;
    private const int KillingNowBonus = 8;
    private const int WatchlistFloor = 65;
    private const int CriticalThreshold = 75;
    private const int TopThreshold = 90;
    /// <summary>Share of the second-strongest tag that adds to the first.</summary>
    private const double SecondTagShare = 0.35;

    private static readonly (ThreatArchetype Archetype, int Weight)[] ArchetypeWeights =
    [
        (ThreatArchetype.HotDropper, 16),
        (ThreatArchetype.BlackOps, 15),
        // Killboard capitals say little about now: a capital seen right now counts through BigGunsSeen instead.
        (ThreatArchetype.Capital, 0),
        (ThreatArchetype.CynoAlt, 11),
        (ThreatArchetype.Hunter, 10),
        (ThreatArchetype.MiningHunter, 10),
        (ThreatArchetype.LargeFleet, 9),
        (ThreatArchetype.NanoGang, 7),
        (ThreatArchetype.Solo, 6),
        (ThreatArchetype.MediumGang, 6),
        (ThreatArchetype.Ganker, 6),
        (ThreatArchetype.SmallGang, 4),
        (ThreatArchetype.CapitalSupport, 4),
        (ThreatArchetype.Explorer, 2),
        (ThreatArchetype.Pve, 0)
    ];

    private const ThreatArchetype Droppers = ThreatArchetype.HotDropper | ThreatArchetype.BlackOps | ThreatArchetype.CynoAlt;
    private const ThreatArchetype Dangerous = Droppers | ThreatArchetype.LargeFleet;
    /// <summary>Pilots whose danger comes from the fleet they fly with.</summary>
    private const ThreatArchetype FleetType = ThreatArchetype.LargeFleet | ThreatArchetype.Capital | ThreatArchetype.MediumGang;
    /// <summary>Pilots who are dangerous on their own.</summary>
    private const ThreatArchetype LoneWolf = ThreatArchetype.Solo | ThreatArchetype.Hunter | ThreatArchetype.MiningHunter | ThreatArchetype.NanoGang;

    /// <summary>
    /// 1 when they have killed in the last week, less when the killboard has gone quiet, so an old capital-drop profile
    /// counts for less than a current one.
    /// </summary>
    public static (double Factor, string? Note) ArchetypeRecency(ZkillCharacterStats stats, DateTime? lastKillUtc, DateTime nowUtc)
    {
        if (stats.ActivePvpKills > 0) return (1, null);
        if (lastKillUtc is { } last)
        {
            var days = (nowUtc - last).TotalDays;
            if (days <= 7) return (1, null);
            return (days <= 30 ? 0.75 : 0.5, $"last kill {(int)days}d ago");
        }

        return stats.KillsLast90Days > 0 ? (0.75, "no kills this week") : (0.5, "no recent kills");
    }

    /// <summary>1 up to 30 minutes old, fading linearly to 0 at 2 hours.</summary>
    public static double Freshness(TimeSpan age) =>
        age <= TimeSpan.FromMinutes(30) ? 1 : age >= TimeSpan.FromHours(2) ? 0 : 1 - (age.TotalMinutes - 30) / 90;

    /// <summary>Capability score from the killboard: what this pilot can do, not what they are doing now.</summary>
    public static ThreatScoreResult Compute(ThreatScoreInput input)
    {
        var reasons = new List<string>();
        var stats = input.Stats;
        var archetypes = input.Classification.Archetypes;
        double score = 0;

        if (stats is null || !stats.HasData)
        {
            reasons.Add("No killboard history");
            return new ThreatScoreResult(5, 0.2, LevelFor(5), reasons);
        }

        var activity = Math.Min(6, stats.ActivePvpKills * 0.6);
        if (activity >= 1)
        {
            score += activity;
            reasons.Add($"+{activity:0} {stats.ActivePvpKills} kills in the last 7 days");
        }

        var danger = Math.Min(4, stats.DangerRatio * 0.04);
        if (danger >= 1)
        {
            score += danger;
            reasons.Add($"+{danger:0} danger ratio {stats.DangerRatio}%");
        }

        var experience = Math.Min(4, Math.Log10(stats.ShipsDestroyed + 1) * 1.35);
        if (experience >= 1)
        {
            score += experience;
            reasons.Add($"+{experience:0} {stats.ShipsDestroyed:N0} career kills");
        }

        // Each tag counts by its weight × how solid its evidence is; the second tag adds a little on top.
        var strengths = input.Classification.Strength;
        var weightedTags = ArchetypeWeights
            .Where(w => w.Weight > 0 && (archetypes & w.Archetype) != 0)
            .Select(w => (w.Archetype, w.Weight, Strength: strengths.TryGetValue(w.Archetype, out var st) ? st : 1.0))
            .Select(w => (w.Archetype, w.Weight, w.Strength, Value: w.Weight * w.Strength))
            .OrderByDescending(w => w.Value)
            .ToList();
        if (weightedTags.Count > 0)
        {
            var lastKill = input.LastKillUtc ?? (input.RecentKillTimesUtc.Count > 0 ? input.RecentKillTimesUtc.Max() : null);
            var (factor, note) = ArchetypeRecency(stats, lastKill, input.NowUtc);
            if (input.Classification.EvidenceWindowDays > ThreatClassifier.EvidenceDays && factor > 0.75)
            {
                (factor, note) = (0.75, $"few kills lately, widened to {input.Classification.EvidenceWindowDays}d");
            }

            var top = weightedTags[0];
            var topValue = (int)Math.Round(top.Value * factor);
            if (topValue > 0)
            {
                score += topValue;
                var detail = new[] { top.Strength < 0.8 ? "thin evidence" : null, note }.Where(x => x is not null);
                var suffix = string.Join(", ", detail);
                reasons.Add($"+{topValue} {ThreatClassifier.Describe(top.Archetype)} profile{(suffix.Length == 0 ? "" : $" ({suffix})")}");
            }

            if (weightedTags.Count > 1)
            {
                var second = weightedTags[1];
                var extra = (int)Math.Round(second.Value * SecondTagShare * factor);
                if (extra > 0)
                {
                    score += extra;
                    reasons.Add($"+{extra} also {ThreatClassifier.Describe(second.Archetype)}");
                }
            }
        }

        var now = input.NowUtc;
        var last3h = input.RecentKillTimesUtc.Count(t => now - t <= TimeSpan.FromHours(3) && t <= now.AddMinutes(5));
        var today = input.RecentKillTimesUtc.Count(t => now - t <= TimeSpan.FromHours(24) && t <= now.AddMinutes(5));
        if (last3h > 0)
        {
            var bonus = Math.Min(4, 1 + last3h);
            score += bonus;
            reasons.Add($"+{bonus} {last3h} kill{(last3h == 1 ? "" : "s")} in the last 3h");
        }
        else if (today > 0)
        {
            var bonus = Math.Min(3, today);
            score += bonus;
            reasons.Add($"+{bonus} {today} kill{(today == 1 ? "" : "s")} today");
        }

        if (IsActiveNow(stats.ActivityByHour, now.Hour))
        {
            score += 2;
            reasons.Add("+2 usually active at this hour");
        }

        if ((archetypes & ThreatArchetype.Inactive) != 0)
        {
            score *= 0.4;
            reasons.Add("×0.4 inactive on the killboard");
        }

        var onlyHarmless = (archetypes & (ThreatArchetype.Explorer | ThreatArchetype.Pve)) != 0
            && (archetypes & ~(ThreatArchetype.Explorer | ThreatArchetype.Pve | ThreatArchetype.NewCharacter | ThreatArchetype.Inactive)) == 0;
        if (onlyHarmless && score > 20)
        {
            score = 20;
            reasons.Add("capped: explorer / PvE profile");
        }

        var finalScore = (int)Math.Round(Math.Clamp(score, 0, CapabilityMax));
        return new ThreatScoreResult(finalScore, Confidence(input), LevelFor(finalScore), reasons);
    }

    /// <summary>
    /// Final score: capability plus what is being seen now, with ceilings that need evidence to lift.
    /// </summary>
    public static ThreatScoreResult ApplySituation(
        ThreatScoreResult capability,
        ThreatArchetype archetypes,
        IReadOnlyList<DateTime> recentKillTimesUtc,
        ThreatSituation situation,
        DateTime nowUtc)
    {
        var now = new List<string>();
        double score = capability.Score;
        var size = Math.Max(1, situation.ObservedGroupSize);
        var corroborated = situation.GroupCorroborated;
        var confirmed = situation.SeenOnKillmail || situation.IndependentReports >= 2;
        var cynoUnlikely = situation.ConfirmedShipGroupId is { } shipGroup && EveShipGroups.CynoUnlikelyHulls.Contains(shipGroup);
        // What they are flying right now beats what the killboard says they usually do.
        var current = cynoUnlikely ? archetypes & ~Droppers : archetypes;
        if (cynoUnlikely && (archetypes & Droppers) != 0)
        {
            now.Add($"flying {situation.ConfirmedShipName ?? "a combat hull"} (tackle), not a cyno right now");
        }

        var cynoStrong = situation.CynoSuspect is { Strength: CynoSuspicionStrength.Strong } && !cynoUnlikely;
        var isDropper = (current & Droppers) != 0 || cynoStrong;
        var dangerous = (current & Dangerous) != 0 || cynoStrong || situation.Watch is not null;
        archetypes = current;
        var freshness = Math.Clamp(situation.SizeFreshness, 0, 1);
        var harmlessHull = situation.ConfirmedShipGroupId is { } hull && EveShipGroups.HarmlessHulls.Contains(hull);

        // ---- group size seen with them, worth less as the report ages
        var groupBonus = size switch { >= 30 => 24, >= 15 => 18, >= 6 => 12, >= 2 => 5, _ => 0 };
        if (!corroborated) groupBonus /= 2;
        var weightedBonus = (int)Math.Round(groupBonus * freshness);
        if (weightedBonus > 0)
        {
            var age = freshness < 1 ? $", {situation.LastSeenMinutes:0}m ago" : string.Empty;
            now.Add(corroborated
                ? $"+{weightedBonus} confirmed with ~{size} pilots{age}"
                : $"+{weightedBonus} reported with ~{size} pilots (unconfirmed{age})");
            score += weightedBonus;
        }

        var freshGroup = freshness >= 0.5;
        if (corroborated && size >= 6 && dangerous && freshGroup)
        {
            score += 6;
            now.Add("+6 confirmed group with a dangerous profile");
        }

        // ---- the things that actually make a fleet deadly right now
        if (corroborated && size >= 6 && freshGroup && situation.BigGunsSeen)
        {
            score += BigGunsBonus;
            now.Add($"+{BigGunsBonus} Black Ops / capitals seen with the fleet");
            if (isDropper)
            {
                score += DropperWithFleetBonus;
                now.Add($"+{DropperWithFleetBonus} hot dropper with their drop fleet");
            }
        }

        if (size >= 6 && freshGroup && situation.ObservedKillsLast3Hours > 0)
        {
            score += KillingNowBonus;
            now.Add($"+{KillingNowBonus} killing in the last 3h");
        }

        if (situation.HistoricGroupSize >= 6 && (size < 6 || !freshGroup))
        {
            var when = situation.HistoricGroupHoursAgo is { } h ? $" {h:0}h ago" : " earlier";
            now.Add($"flew with ~{situation.HistoricGroupSize}{when} (different roam, doesn't count)");
        }

        // ---- camping a system is more dangerous than passing through
        if (situation.Camp is { } camp)
        {
            var bonus = size >= 6 ? 10 : 6;
            score += bonus;
            now.Add($"+{bonus} {camp.Describe(nowUtc)}");
        }

        // ---- a fleet pilot without their fleet is much less of a threat
        var fleetPilot = (archetypes & FleetType) != 0 && (archetypes & LoneWolf) == 0;
        if (fleetPilot && !isDropper && (size <= 5 || !freshGroup))
        {
            score -= FleetPilotAlonePenalty;
            now.Add($"−{FleetPilotAlonePenalty} fleet pilot seen without a fleet");
        }

        // ---- seen alone repeatedly: their fleet isn't with them right now
        if (situation.AloneSightings >= 2 && situation.GroupSightings == 0)
        {
            var penalty = Math.Min(10, situation.AloneSightings * 3);
            score -= penalty;
            now.Add($"−{penalty} seen alone in {situation.AloneSightings} reports");
        }

        if (situation.CynoSuspect is { } suspect)
        {
            var bonus = suspect.Strength == CynoSuspicionStrength.Strong ? 8 : 5;
            score += bonus;
            now.Add($"+{bonus} possible cyno for {suspect.LinkedTo}");
        }

        // ---- ceilings
        var smallOrSolo = !corroborated || size <= 5 || !freshGroup;
        if (smallOrSolo)
        {
            if (isDropper && !cynoUnlikely && !harmlessHull)
            {
                if (score < DropperAloneFloor)
                {
                    score = DropperAloneFloor;
                    now.Add("raised: a dropper alone may be the cyno");
                }

                if (score > DropperAloneCap)
                {
                    score = DropperAloneCap;
                    now.Add("capped: dropper without a confirmed fleet");
                }
            }
            else
            {
                var (cap, why) = size <= 1 || !freshGroup
                    ? (SoloCap, "capped: seen solo")
                    : size <= 5
                        ? corroborated ? (SmallGangCap, "capped: small gang") : (SmallGangUnconfirmedCap, "capped: small gang, unconfirmed")
                        : (SmallGangCap, "capped: group size not confirmed");
                if (isDropper) why = "capped: dropper seen in a hull that rarely carries a cyno";
                if (score > cap)
                {
                    score = cap;
                    now.Add(why);
                }
            }
        }

        if (harmlessHull && score > HarmlessHullCap)
        {
            score = HarmlessHullCap;
            now.Add("capped: seen in a pod, shuttle, mining ship or hauler");
        }

        if ((!confirmed || capability.Confidence < 0.5) && score > UnconfirmedCap && !(isDropper && !cynoUnlikely && score <= DropperAloneCap))
        {
            score = UnconfirmedCap;
            now.Add("capped: not confirmed by a second report or killmail");
        }

        // ---- not seen for a while: the "right now" part fades
        if (situation.LastSeenMinutes > 60)
        {
            var decay = Math.Min(MaxLastSeenDecay, (int)((situation.LastSeenMinutes - 60) / 10));
            var floor = capability.Score * 0.6;
            var decayed = Math.Max(Math.Min(score, floor), score - decay);
            if (decayed < score)
            {
                now.Add($"−{score - decayed:0} not seen for {FormatMinutes(situation.LastSeenMinutes)}");
                score = decayed;
            }
        }

        if (situation.Watch is { Kind: ThreatWatchKind.Pilot } watch && score < WatchlistFloor)
        {
            score = WatchlistFloor;
            now.Add(string.IsNullOrWhiteSpace(watch.Label) ? "raised: on your watchlist" : $"raised: watchlist ({watch.Label})");
        }

        var killingNow = situation.ObservedKillsLast3Hours > 0;
        var criticalAllowed = corroborated && size >= 10 && dangerous && freshGroup && (situation.BigGunsSeen || killingNow);
        if (!criticalAllowed && score >= CriticalThreshold)
        {
            score = CriticalThreshold - 1;
            now.Add("capped: Critical needs a confirmed, dangerous group of 10+ that is killing now or has Black Ops / capitals");
        }

        var recentKills = killingNow || recentKillTimesUtc.Any(t => nowUtc - t <= TimeSpan.FromHours(3));
        var topAllowed = criticalAllowed && size >= 20 && situation.BigGunsSeen && recentKills;
        if (!topAllowed && score >= TopThreshold)
        {
            score = TopThreshold - 1;
            now.Add("capped: 90+ needs a confirmed 20+ fleet with Black Ops or capitals and kills in the last 3h");
        }

        var finalScore = (int)Math.Round(Math.Clamp(score, 0, 100));
        var reasons = new List<string> { $"Capability {capability.Score}" };
        reasons.AddRange(capability.Reasons.Select(r => "  " + r));
        if (now.Count > 0)
        {
            reasons.Add("Right now");
            reasons.AddRange(now.Select(r => "  " + r));
        }

        var confidence = capability.Confidence;
        if (confirmed) confidence = Math.Min(1, confidence + 0.1);
        return new ThreatScoreResult(finalScore, Math.Round(confidence, 2), LevelFor(finalScore), reasons);
    }

    private static string FormatMinutes(double minutes) =>
        minutes < 120 ? $"{minutes:0}m" : $"{minutes / 60:0.#}h";

    public static ThreatLevel LevelFor(int score) => score switch
    {
        < 25 => ThreatLevel.Low,
        < 50 => ThreatLevel.Medium,
        < 75 => ThreatLevel.High,
        _ => ThreatLevel.Critical
    };

    /// <summary>True when the current UTC hour is clearly above this pilot's average hourly activity.</summary>
    public static bool IsActiveNow(IReadOnlyList<int> activityByHour, int hourUtc)
    {
        if (activityByHour.Count != 24) return false;
        var total = activityByHour.Sum();
        if (total < 10) return false;
        // Count the neighbouring hours as well: kill timestamps are noisy.
        var window = activityByHour[(hourUtc + 23) % 24] + activityByHour[hourUtc] + activityByHour[(hourUtc + 1) % 24];
        return window / (double)total >= 3.0 / 24 * 1.5;
    }

    private static double Confidence(ThreatScoreInput input)
    {
        var confidence = 0.3;
        if (input.DeepAnalysisComplete) confidence += 0.3 * Math.Min(1, input.DeepKillmailCount / 20.0);
        var sample = (input.Stats?.ShipsDestroyed ?? 0) + (input.Stats?.ShipsLost ?? 0);
        confidence += 0.4 * Math.Min(1, sample / 50.0);
        return Math.Round(Math.Clamp(confidence, 0, 1), 2);
    }
}
