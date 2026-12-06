using Hisa.Core.Models;

namespace Hisa.Services.Alerts;

/// <summary>
/// One-time move from the old mixed "threat sighting" rule (watchlist and/or minimum score, anywhere)
/// to separate watchlist and score rules that default to the open map.
/// </summary>
public static class ThreatAlertRuleMigration
{
    public const int DefaultMinimumScore = 75;

    public static List<AlertRule> Migrate(IReadOnlyList<AlertRule> rules)
    {
        var result = new List<AlertRule>(rules.Count + 1);
        foreach (var rule in rules)
        {
            if (rule.EventType != AlertEventType.ThreatSighting)
            {
                result.Add(rule);
                continue;
            }

            var scope = rule.ScopeMode == AlertLocationScopeMode.Global ? AlertLocationScopeMode.OpenMap : rule.ScopeMode;
            var hasScore = rule.ThreatMinimumScore > 0;
            if (rule.ThreatIncludeWatchlist || !hasScore)
            {
                result.Add(Copy(rule, rule.Id, rule.Name, AlertEventType.ThreatSighting, scope, 0));
            }

            if (hasScore)
            {
                // A score-only rule becomes the score rule itself; a mixed one gets a new score twin.
                var id = rule.ThreatIncludeWatchlist ? Guid.NewGuid().ToString("N") : rule.Id;
                var name = rule.ThreatIncludeWatchlist ? $"{rule.Name} (score {rule.ThreatMinimumScore}+)" : rule.Name;
                result.Add(Copy(rule, id, name, AlertEventType.ThreatScore, scope, rule.ThreatMinimumScore));
            }
        }

        if (result.All(r => r.EventType != AlertEventType.ThreatScore))
        {
            result.Add(new AlertRule
            {
                Id = Guid.NewGuid().ToString("N"),
                Name = "High-threat pilot seen",
                Enabled = true,
                EventType = AlertEventType.ThreatScore,
                ScopeMode = AlertLocationScopeMode.OpenMap,
                ThreatMinimumScore = DefaultMinimumScore,
                CooldownSeconds = 60,
                Actions = [AlertActionType.ShowPopup, AlertActionType.PlaySound]
            });
        }

        return result;
    }

    private static AlertRule Copy(AlertRule rule, string id, string name, AlertEventType eventType, AlertLocationScopeMode scope, int minimumScore) => new()
    {
        Id = id,
        Name = name,
        Enabled = rule.Enabled,
        EventType = eventType,
        ScopeMode = scope,
        CharacterIds = rule.CharacterIds,
        CharacterNames = rule.CharacterNames,
        RegionIds = rule.RegionIds,
        DistanceMode = rule.DistanceMode,
        MaxJumps = rule.MaxJumps,
        IncludeAnsiblexLinks = rule.IncludeAnsiblexLinks,
        ShowClearIntelReports = rule.ShowClearIntelReports,
        TextPattern = rule.TextPattern,
        UseRegex = rule.UseRegex,
        ThreatIncludeWatchlist = eventType == AlertEventType.ThreatSighting,
        ThreatMinimumScore = minimumScore,
        CooldownSeconds = rule.CooldownSeconds,
        SoundFile = rule.SoundFile,
        SoundVolume = rule.SoundVolume,
        Actions = rule.Actions
    };
}
