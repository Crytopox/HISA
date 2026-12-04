using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

public sealed record ThreatScoreInput(
    ZkillCharacterStats? Stats,
    ThreatClassification Classification,
    bool DeepAnalysisComplete,
    int DeepKillmailCount,
    int RecentLocalSightings,
    DateTime NowUtc);

/// <summary>Explainable 0–100 threat score. Every point added carries a reason for the UI tooltip.</summary>
public static class ThreatScoreCalculator
{
    private static readonly (ThreatArchetype Archetype, int Weight)[] ArchetypeWeights =
    [
        (ThreatArchetype.HotDropper, 30),
        (ThreatArchetype.BlackOps, 26),
        (ThreatArchetype.Capital, 22),
        (ThreatArchetype.CynoAlt, 20),
        (ThreatArchetype.Hunter, 18),
        (ThreatArchetype.NanoGang, 14),
        (ThreatArchetype.LargeFleet, 12),
        (ThreatArchetype.Solo, 12),
        (ThreatArchetype.MediumGang, 10),
        (ThreatArchetype.Ganker, 10),
        (ThreatArchetype.SmallGang, 8),
        (ThreatArchetype.Explorer, 2),
        (ThreatArchetype.Pve, 0)
    ];

    public static ThreatScoreResult Compute(ThreatScoreInput input)
    {
        var reasons = new List<string>();
        var stats = input.Stats;
        var archetypes = input.Classification.Archetypes;
        double score = 0;

        if (stats is null || !stats.HasData)
        {
            var local = Math.Min(10, input.RecentLocalSightings * 2);
            if (local > 0) reasons.Add($"+{local} seen {input.RecentLocalSightings}× nearby in 24h");
            reasons.Insert(0, "No killboard history");
            var unknownScore = 5 + local;
            return new ThreatScoreResult(unknownScore, 0.2, LevelFor(unknownScore), reasons);
        }

        var activity = Math.Min(25, stats.ActivePvpKills * 2.5);
        if (activity > 0)
        {
            score += activity;
            reasons.Add($"+{activity:0} {stats.ActivePvpKills} kills in the last 7 days");
        }

        var danger = Math.Min(15, stats.DangerRatio * 0.15);
        if (danger >= 1)
        {
            score += danger;
            reasons.Add($"+{danger:0} danger ratio {stats.DangerRatio}%");
        }

        var experience = Math.Min(15, Math.Log10(stats.ShipsDestroyed + 1) * 5);
        if (experience >= 1)
        {
            score += experience;
            reasons.Add($"+{experience:0} {stats.ShipsDestroyed:N0} career kills");
        }

        var archetypeBonus = 0;
        foreach (var (archetype, weight) in ArchetypeWeights)
        {
            if ((archetypes & archetype) != 0 && weight > archetypeBonus)
            {
                archetypeBonus = weight;
                if (weight > 0)
                {
                    reasons.RemoveAll(r => r.Contains(" profile", StringComparison.Ordinal));
                    reasons.Add($"+{weight} {ThreatClassifier.Describe(archetype)} profile");
                }
            }
        }

        score += archetypeBonus;

        if (IsActiveNow(stats.ActivityByHour, input.NowUtc.Hour))
        {
            score += 5;
            reasons.Add("+5 usually active at this hour");
        }

        var localPresence = Math.Min(10, input.RecentLocalSightings * 2);
        if (localPresence > 0)
        {
            score += localPresence;
            reasons.Add($"+{localPresence} seen {input.RecentLocalSightings}× nearby in 24h");
        }

        if ((archetypes & ThreatArchetype.Inactive) != 0)
        {
            score *= 0.4;
            reasons.Add("×0.4 inactive on the killboard");
        }

        var onlyHarmless = (archetypes & (ThreatArchetype.Explorer | ThreatArchetype.Pve)) != 0
            && (archetypes & ~(ThreatArchetype.Explorer | ThreatArchetype.Pve | ThreatArchetype.NewCharacter | ThreatArchetype.Inactive)) == 0;
        if (onlyHarmless && score > 25)
        {
            score = 25;
            reasons.Add("capped: explorer / PvE profile");
        }

        var finalScore = (int)Math.Round(Math.Clamp(score, 0, 100));
        return new ThreatScoreResult(finalScore, Confidence(input), LevelFor(finalScore), reasons);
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
