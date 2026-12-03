using System.Runtime.CompilerServices;
using Hisa.Core.Models;

namespace Hisa.Rendering;

public static class SovUpgradeFilters
{
    public static readonly HashSet<string> SingleLevelNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Advanced Logistics Network",
        "Cynosural Navigation",
        "Cynosural Suppression",
        "Electric Stability Generator",
        "Exotic Stability Generator",
        "Gamma Stability Generator",
        "Plasma Stability Generator",
        "Supercapital Construction Facilities"
    };

    public const string ExplorationDetectorName = "Exploration Detector";

    public static bool IsSingleLevel(string upgradeName) => SingleLevelNames.Contains(upgradeName);

    public static string BuildFilterKey(SovUpgradeEntry upgrade)
    {
        return IsSingleLevel(upgrade.UpgradeName)
            ? upgrade.UpgradeName
            : $"{upgrade.UpgradeName}|{Math.Clamp(upgrade.Tier, 1, 3)}";
    }

    public static IEnumerable<SovUpgradeEntry> GetVisible(
        IReadOnlyList<SovUpgradeEntry> upgrades,
        IEnumerable<string>? selectedKeys)
    {
        if (selectedKeys is null || upgrades.Count == 0)
        {
            return upgrades;
        }

        var set = GetKeySet(selectedKeys);
        if (set.Count == 0)
        {
            return [];
        }

        return upgrades.Where(x => set.Contains(BuildFilterKey(x)));
    }

    // Called per node per frame; the selected-key collection is replaced (never mutated) when the
    // selection changes, so build its lookup set once per instance.
    private static readonly ConditionalWeakTable<IEnumerable<string>, HashSet<string>> KeySets = new();
    private static readonly ConditionalWeakTable<IEnumerable<string>, string> Signatures = new();

    private static HashSet<string> GetKeySet(IEnumerable<string> selectedKeys)
    {
        if (selectedKeys is HashSet<string> hashSet && hashSet.Comparer.Equals(StringComparer.OrdinalIgnoreCase))
        {
            return hashSet;
        }

        return KeySets.GetValue(selectedKeys, static keys => keys.ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    public static string BuildSignature(IEnumerable<string>? selectedKeys)
    {
        if (selectedKeys is null)
        {
            return "*";
        }

        if (selectedKeys is HashSet<string>)
        {
            return BuildSignatureCore(selectedKeys);
        }

        return Signatures.GetValue(selectedKeys, static keys => BuildSignatureCore(keys));
    }

    private static string BuildSignatureCore(IEnumerable<string>? selectedKeys)
    {
        if (selectedKeys is null)
        {
            return "*";
        }

        var keys = selectedKeys
            .Where(k => !string.IsNullOrWhiteSpace(k))
            .Select(k => k.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(k => k, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        return keys.Length == 0 ? "-" : string.Join('\u001f', keys);
    }
}
