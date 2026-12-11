using Hisa.Core.Models;

namespace Hisa.Core.Standings;

/// <summary>Decides whether a killmail was made by our side.</summary>
public static class KillmailStanding
{
    /// <summary>
    /// A kill is friendly when most of its player attackers (NPCs and structures without a pilot don't count) are in
    /// our alliance or coalition. Friendly kills show blue on the map, raise no alerts and aren't tracked as threats.
    /// </summary>
    public static bool IsFriendlyKill(IntelKillmailDetails? killmail, StandingsIndex standings)
    {
        if (killmail is null || standings.OwnAlliance is null) return false;
        var players = 0;
        var friendly = 0;
        foreach (var attacker in killmail.Attackers)
        {
            if (attacker.CharacterId is not > 0) continue;
            players++;
            if (standings.IsFriendly(attacker.AllianceId)) friendly++;
        }

        return players > 0 && friendly * 2 > players;
    }
}
