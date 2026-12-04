using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>A killmail attacker worth adding to the tracker, and why.</summary>
public sealed record KillmailPick(IntelKillmailAttacker Attacker, string Role);

/// <summary>
/// Picks the few attackers on a killmail that matter (final blow, Black Ops / capital pilots, the likely cyno), so a
/// 60-pilot mail doesn't flood the tracker with 60 rows.
/// </summary>
public static class KillmailRelevance
{
    public const int MaxPicks = 4;

    private static readonly IReadOnlySet<int> CynoHulls = new HashSet<int> { EveShipGroups.ForceRecon, EveShipGroups.CovertOps };

    public static IReadOnlyList<KillmailPick> Pick(IReadOnlyList<IntelKillmailAttacker> attackers, Func<int, int?> groupOfType,
        ISet<long>? exclude = null, int max = MaxPicks)
    {
        var candidates = attackers.Where(a => a.CharacterId is > 0 && exclude?.Contains(a.CharacterId!.Value) != true).ToList();
        int? Group(IntelKillmailAttacker a) => a.ShipTypeId is { } t ? groupOfType(t) : null;
        var bigGuns = attackers.Any(a => Group(a) is { } g && (g == EveShipGroups.BlackOps || EveShipGroups.Capitals.Contains(g)));

        var picks = new List<KillmailPick>();
        var taken = new HashSet<long>();
        void Add(IEnumerable<IntelKillmailAttacker> source, Func<IntelKillmailAttacker, string> role)
        {
            foreach (var a in source)
            {
                if (picks.Count >= max) return;
                if (taken.Add(a.CharacterId!.Value)) picks.Add(new KillmailPick(a, role(a)));
            }
        }

        Add(candidates.Where(a => a.FinalBlow), _ => "final blow");
        Add(candidates.Where(a => Group(a) == EveShipGroups.BlackOps), _ => "Black Ops");
        Add(candidates.Where(a => Group(a) is { } g && EveShipGroups.Capitals.Contains(g)), _ => "capital");
        if (bigGuns) Add(candidates.Where(a => Group(a) is { } g && CynoHulls.Contains(g)), _ => "likely cyno");
        Add(candidates.Where(a => a.DamageDone > 0).OrderByDescending(a => a.DamageDone).Take(1), _ => "top damage");
        return picks;
    }
}
