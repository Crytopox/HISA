namespace Hisa.Core.ThreatIntel;

/// <summary>
/// Pilots who end up on a killmail as an attacker of their own side's pilot by accident (a stray drone, a smartbomb, a
/// bomb, a misclick). They were in the system, but they weren't fighting with the killers: such an attacker must not link
/// to the others on the mail, veto their own fleet, make their alliance look like it fights alongside the killers, or
/// credit the kill to their own fleet.
/// </summary>
public static class FriendlyFire
{
    /// <summary>A lone attacker of their side below this share of the mail's damage only brushed the kill.</summary>
    public const double TinyDamageShare = 0.01;

    /// <summary>Same side: the same alliance, or the same corporation when neither has an alliance.</summary>
    public static bool SameSide(long? allianceA, long? corporationA, long? allianceB, long? corporationB) =>
        allianceA is > 0 || allianceB is > 0
            ? allianceA is > 0 && allianceA == allianceB
            : corporationA is > 0 && corporationA == corporationB;

    /// <summary>
    /// A lone pilot of their side (known alliance or corp) with a sliver of the damage and no final blow: an incidental hit.
    /// Pilots with no known affiliation are never judged this way: there is no side to count.
    /// </summary>
    public static bool IsIncidental(long? alliance, long? corporation, int damage, int totalDamage, int pilotsOfTheirSide, bool finalBlow) =>
        (alliance is > 0 || corporation is > 0)
        && !finalBlow && pilotsOfTheirSide <= 1 && totalDamage > 0 && damage < totalDamage * TinyDamageShare;
}
