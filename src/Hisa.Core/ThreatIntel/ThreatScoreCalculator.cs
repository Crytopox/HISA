using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Killboard inputs for the capability part of the score.</summary>
public sealed record ThreatScoreInput(
    ZkillCharacterStats? Stats,
    ThreatClassification Classification,
    bool DeepAnalysisComplete,
    int DeepKillmailCount,
    IReadOnlyList<DateTime> RecentKillTimesUtc,
    DateTime NowUtc);

/// <summary>What live intel and killmails currently say about a pilot (or group).</summary>
public sealed record ThreatSituation
{
    public static ThreatSituation None { get; } = new();

    /// <summary>Largest group size seen with them recently (reported "+N", killmail attackers, inferred group).</summary>
    public int ObservedGroupSize { get; init; } = 1;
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
}

/// <summary>
/// Explainable 0–100 threat score in two layers. <see cref="Compute"/> scores what the pilot is capable of from the
/// killboard (0–60). <see cref="ApplySituation"/> adds what is being seen right now and caps the result, so scores
/// near 100 are reserved for confirmed, dangerous groups rather than a scary killboard alone.
/// </summary>
public static class ThreatScoreCalculator
{
    public const int CapabilityMax = 60;
    private const int UnconfirmedCap = 60;
    private const int SoloCap = 55;
    private const int DropperAloneFloor = 55;
    private const int DropperAloneCap = 70;
    private const int WatchlistFloor = 65;
    private const int CriticalThreshold = 75;
    private const int TopThreshold = 90;

    private static readonly (ThreatArchetype Archetype, int Weight)[] ArchetypeWeights =
    [
        (ThreatArchetype.HotDropper, 22),
        (ThreatArchetype.BlackOps, 20),
        (ThreatArchetype.Capital, 18),
        (ThreatArchetype.CynoAlt, 15),
        (ThreatArchetype.Hunter, 14),
        (ThreatArchetype.MiningHunter, 14),
        (ThreatArchetype.LargeFleet, 12),
        (ThreatArchetype.NanoGang, 10),
        (ThreatArchetype.Solo, 8),
        (ThreatArchetype.MediumGang, 8),
        (ThreatArchetype.Ganker, 8),
        (ThreatArchetype.SmallGang, 6),
        (ThreatArchetype.Explorer, 2),
        (ThreatArchetype.Pve, 0)
    ];

    private const ThreatArchetype Droppers = ThreatArchetype.HotDropper | ThreatArchetype.BlackOps | ThreatArchetype.CynoAlt;
    private const ThreatArchetype Dangerous = Droppers | ThreatArchetype.Capital | ThreatArchetype.LargeFleet;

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

        var activity = Math.Min(12, stats.ActivePvpKills * 1.2);
        if (activity >= 1)
        {
            score += activity;
            reasons.Add($"+{activity:0} {stats.ActivePvpKills} kills in the last 7 days");
        }

        var danger = Math.Min(8, stats.DangerRatio * 0.08);
        if (danger >= 1)
        {
            score += danger;
            reasons.Add($"+{danger:0} danger ratio {stats.DangerRatio}%");
        }

        var experience = Math.Min(8, Math.Log10(stats.ShipsDestroyed + 1) * 2.7);
        if (experience >= 1)
        {
            score += experience;
            reasons.Add($"+{experience:0} {stats.ShipsDestroyed:N0} career kills");
        }

        var (archetypeBonus, archetype) = ArchetypeWeights
            .Where(w => (archetypes & w.Archetype) != 0)
            .Select(w => (w.Weight, w.Archetype))
            .DefaultIfEmpty((0, ThreatArchetype.None))
            .MaxBy(w => w.Item1);
        if (archetypeBonus > 0)
        {
            score += archetypeBonus;
            reasons.Add($"+{archetypeBonus} {ThreatClassifier.Describe(archetype)} profile");
        }

        var now = input.NowUtc;
        var last3h = input.RecentKillTimesUtc.Count(t => now - t <= TimeSpan.FromHours(3) && t <= now.AddMinutes(5));
        var today = input.RecentKillTimesUtc.Count(t => now - t <= TimeSpan.FromHours(24) && t <= now.AddMinutes(5));
        if (last3h > 0)
        {
            var bonus = Math.Min(6, 2 + last3h * 2);
            score += bonus;
            reasons.Add($"+{bonus} {last3h} kill{(last3h == 1 ? "" : "s")} in the last 3h");
        }
        else if (today > 0)
        {
            var bonus = Math.Min(4, 1 + today);
            score += bonus;
            reasons.Add($"+{bonus} {today} kill{(today == 1 ? "" : "s")} today");
        }

        if (IsActiveNow(stats.ActivityByHour, now.Hour))
        {
            score += 3;
            reasons.Add("+3 usually active at this hour");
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
        var cynoStrong = situation.CynoSuspect is { Strength: CynoSuspicionStrength.Strong };
        var isDropper = (archetypes & Droppers) != 0 || cynoStrong;
        var cynoUnlikely = situation.ConfirmedShipGroupId is { } shipGroup && EveShipGroups.CynoUnlikelyHulls.Contains(shipGroup);
        var dangerous = (archetypes & Dangerous) != 0 || cynoStrong || situation.Watch is not null;

        // ---- group size seen with them
        var groupBonus = size switch { >= 15 => 30, >= 6 => 18, >= 2 => 8, _ => 0 };
        if (groupBonus > 0)
        {
            if (!corroborated)
            {
                groupBonus /= 2;
                now.Add($"+{groupBonus} reported with ~{size} pilots (unconfirmed)");
            }
            else
            {
                now.Add($"+{groupBonus} confirmed with ~{size} pilots");
            }

            score += groupBonus;
        }

        if (corroborated && size >= 6 && dangerous)
        {
            score += 10;
            now.Add("+10 confirmed group with a dangerous profile");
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
        var smallOrSolo = !corroborated || size <= 5;
        if (smallOrSolo)
        {
            if (isDropper && !cynoUnlikely)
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
            else if (score > SoloCap)
            {
                score = SoloCap;
                now.Add(isDropper ? "capped: dropper seen in a hull that rarely carries a cyno" : "capped: solo / small group");
            }
        }

        if ((!confirmed || capability.Confidence < 0.5) && score > UnconfirmedCap && !(isDropper && !cynoUnlikely && score <= DropperAloneCap))
        {
            score = UnconfirmedCap;
            now.Add("capped: not confirmed by a second report or killmail");
        }

        if (situation.Watch is { } watch && score < WatchlistFloor)
        {
            score = WatchlistFloor;
            now.Add(string.IsNullOrWhiteSpace(watch.Label) ? "raised: on your watchlist" : $"raised: watchlist ({watch.Label})");
        }

        var criticalAllowed = corroborated && size >= 6 && dangerous;
        if (!criticalAllowed && score >= CriticalThreshold)
        {
            score = CriticalThreshold - 1;
            now.Add("capped: Critical needs a confirmed group of 6+");
        }

        var recentKills = recentKillTimesUtc.Any(t => nowUtc - t <= TimeSpan.FromHours(3)) || situation.ObservedKillsLast3Hours > 0;
        var topAllowed = criticalAllowed && size >= 15 && (archetypes & (Droppers | ThreatArchetype.Capital)) != 0 && recentKills;
        if (!topAllowed && score >= TopThreshold)
        {
            score = TopThreshold - 1;
            now.Add("capped: 90+ needs a confirmed 15+ drop or capital fleet with kills in the last 3h");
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
