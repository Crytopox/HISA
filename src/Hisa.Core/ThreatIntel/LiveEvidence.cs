using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>Behaviour tags from killmails HISA saw live: fresher than anything the killboard profile has.</summary>
public static class LiveEvidence
{
    public static (ThreatArchetype Archetypes, IReadOnlyList<string> Reasons) For(
        long characterId,
        IReadOnlyList<KillmailParticipant> participants,
        Func<int, int?> groupOfType,
        DateTime nowUtc)
    {
        var window = TimeSpan.FromDays(ThreatClassifier.EvidenceDays);
        var mails = participants.Where(p => nowUtc - p.TimestampUtc <= window).GroupBy(p => p.KillmailId)
            .Where(g => g.Any(p => p.CharacterId == characterId && !p.IsVictim))
            .Select(g => g.ToList())
            .ToList();
        if (mails.Count == 0) return (ThreatArchetype.None, []);

        var archetypes = ThreatArchetype.None;
        var reasons = new List<string>();
        int? Group(int? type) => type is { } t ? groupOfType(t) : null;
        string Ago(DateTime t) => (nowUtc - t).TotalHours < 24 ? $"{Math.Max(1, (int)(nowUtc - t).TotalHours)}h ago" : $"{(int)(nowUtc - t).TotalDays}d ago";

        var blops = mails.Select(m => m.First(p => p.CharacterId == characterId && !p.IsVictim))
            .Where(p => Group(p.ShipTypeId) == EveShipGroups.BlackOps).OrderByDescending(p => p.TimestampUtc).FirstOrDefault();
        if (blops is not null)
        {
            archetypes |= ThreatArchetype.BlackOps;
            reasons.Add($"Black Ops on a killmail {Ago(blops.TimestampUtc)} (seen live)");
        }

        var cyno = mails.Where(m =>
            {
                var self = m.First(p => p.CharacterId == characterId && !p.IsVictim);
                if (Group(self.ShipTypeId) is not (EveShipGroups.ForceRecon or EveShipGroups.CovertOps)) return false;
                return m.Any(p => !p.IsVictim && p.CharacterId != characterId && Group(p.ShipTypeId) is { } g
                                  && (g == EveShipGroups.BlackOps || EveShipGroups.Capitals.Contains(g)));
            })
            .Select(m => m[0].TimestampUtc).OrderDescending().FirstOrDefault();
        if (cyno != default)
        {
            archetypes |= ThreatArchetype.CynoAlt;
            reasons.Add($"cyno hull on a drop {Ago(cyno)} (seen live)");
        }

        var mining = mails.Count(m => m.FirstOrDefault(p => p.IsVictim) is { } v && EveShipGroups.IsMiningShip(v.ShipTypeId, Group(v.ShipTypeId)));
        if (mining >= 2 && mining >= mails.Count * 0.3)
        {
            archetypes |= ThreatArchetype.MiningHunter;
            reasons.Add($"{mining} of {mails.Count} kills seen live were mining ships");
        }

        return (archetypes, reasons);
    }
}
