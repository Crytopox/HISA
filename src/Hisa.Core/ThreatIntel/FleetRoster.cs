using Hisa.Core.Models;

namespace Hisa.Core.ThreatIntel;

/// <summary>
/// Builds a fleet's roster from the killmails it appears on: every allied attacker joins, so a second kill shows
/// whether its 30 pilots are the same 25 plus 5 new. Members who die drop out until they are seen again after a refit.
/// </summary>
public static class FleetRoster
{
    /// <summary>A pilot who died is only back once seen this long after the death (time to reship and return).</summary>
    public static readonly TimeSpan RefitCooldown = TimeSpan.FromMinutes(5);

    /// <summary>Members seen this recently count towards the fleet's strength.</summary>
    public static readonly TimeSpan ActiveWindow = TimeSpan.FromMinutes(90);

    private static readonly HashSet<int> CapsuleTypeIds = [670, 33328];

    private sealed class Entry
    {
        public required long CharacterId;
        public string? Name;
        public DateTime FirstSeen;
        public DateTime LastSeen;
        public int? LastShip;
        public int Killmails;
        public DateTime? DiedAt;
        public bool DiedInPod;
    }

    /// <param name="participants">Killmail participants HISA saw live (any order).</param>
    /// <param name="memberIds">The group's known members (from intel and co-sightings).</param>
    /// <param name="lastSeenElsewhere">Latest intel sighting per member, which can also bring a lost pilot back.</param>
    /// <returns>The roster, or null when none of the group's killmails were seen.</returns>
    public static RosterView? Build(
        IReadOnlyList<KillmailParticipant> participants,
        IReadOnlyCollection<long> memberIds,
        IReadOnlyDictionary<long, DateTime>? lastSeenElsewhere,
        DateTime nowUtc)
    {
        if (memberIds.Count == 0 || participants.Count == 0) return null;
        var roster = new Dictionary<long, Entry>();
        var known = new HashSet<long>(memberIds);
        int lastTotal = 0, lastKnown = 0, mails = 0;
        var killIds = new List<long>();
        var lossIds = new List<long>();
        DateTime? lastMail = null;

        foreach (var mail in participants.GroupBy(p => p.KillmailId).OrderBy(g => g.Min(p => p.TimestampUtc)))
        {
            var time = mail.Min(p => p.TimestampUtc);
            // Friendly fire: the victim's own side on the mail by accident is no kill of theirs.
            var victims = mail.Where(p => p.IsVictim).ToList();
            var attackers = mail.Where(p => !p.IsVictim && !victims.Any(v =>
                FriendlyFire.SameSide(p.AllianceId, p.CorporationId, v.AllianceId, v.CorporationId))).ToList();

            // The fleet's side of the mail: the allied bloc holding the most known members. Third parties are ignored.
            var bloc = attackers.GroupBy(AllyKey)
                .Select(g => (Pilots: g.ToList(), KnownCount: g.Count(p => known.Contains(p.CharacterId))))
                .Where(b => b.KnownCount > 0)
                .OrderByDescending(b => b.KnownCount).ThenByDescending(b => b.Pilots.Count)
                .FirstOrDefault();
            if (bloc.Pilots is { Count: > 0 })
            {
                mails++;
                killIds.Add(mail.Key);
                lastMail = time;
                lastTotal = bloc.Pilots.Count;
                lastKnown = bloc.Pilots.Count(p => roster.ContainsKey(p.CharacterId) || known.Contains(p.CharacterId));
                foreach (var pilot in bloc.Pilots)
                {
                    known.Add(pilot.CharacterId);
                    var entry = Get(roster, pilot, time);
                    Seen(entry, time, pilot.ShipTypeId);
                    entry.Killmails++;
                }
            }

            foreach (var victim in mail.Where(p => p.IsVictim && known.Contains(p.CharacterId)))
            {
                if (!lossIds.Contains(mail.Key)) lossIds.Add(mail.Key);
                var entry = Get(roster, victim, time);
                if (entry.DiedAt is null || time > entry.DiedAt)
                {
                    entry.DiedAt = time;
                    entry.DiedInPod = victim.ShipTypeId is { } ship && CapsuleTypeIds.Contains(ship);
                }

                entry.LastSeen = entry.LastSeen > time ? entry.LastSeen : time;
            }
        }

        if (mails == 0 && roster.Count == 0) return null;

        if (lastSeenElsewhere is not null)
        {
            foreach (var (id, seen) in lastSeenElsewhere)
            {
                if (!roster.TryGetValue(id, out var entry)) continue;
                Seen(entry, seen, null);
            }
        }

        var members = roster.Values.Select(e => new RosterMember(e.CharacterId, e.Name, e.FirstSeen, e.LastSeen, e.LastShip,
                e.Killmails, e.DiedAt, e.DiedInPod,
                e.DiedAt is not null ? RosterStatus.Lost
                : nowUtc - e.LastSeen <= ActiveWindow ? RosterStatus.Active : RosterStatus.Gone))
            .OrderBy(m => m.Status).ThenByDescending(m => m.LastSeenUtc)
            .ToList();
        return new RosterView
        {
            Members = members,
            LastMailTotal = lastTotal,
            LastMailKnown = lastKnown,
            LastMailUtc = lastMail,
            KillmailCount = mails,
            KillmailIds = killIds,
            LossKillmailIds = lossIds
        };
    }

    // No affiliation at all (rare, test data): one shared bloc, as the tracker's pairing does.
    private static long AllyKey(KillmailParticipant p) => p.AllianceId is > 0 ? p.AllianceId.Value : -(p.CorporationId ?? 0);

    private static Entry Get(Dictionary<long, Entry> roster, KillmailParticipant p, DateTime time)
    {
        if (!roster.TryGetValue(p.CharacterId, out var entry))
        {
            entry = new Entry { CharacterId = p.CharacterId, FirstSeen = time, LastSeen = time };
            roster[p.CharacterId] = entry;
        }

        if (string.IsNullOrWhiteSpace(entry.Name) && !string.IsNullOrWhiteSpace(p.Name)) entry.Name = p.Name;
        return entry;
    }

    /// <summary>
    /// Records an appearance. Only one well after a death brings the pilot back: a mail stamped just after it can still
    /// list them, because they only needed to land damage before dying.
    /// </summary>
    private static void Seen(Entry entry, DateTime time, int? ship)
    {
        if (time > entry.LastSeen) entry.LastSeen = time;
        if (time < entry.FirstSeen) entry.FirstSeen = time;
        if (entry.DiedAt is { } died)
        {
            if (time <= died + RefitCooldown) return;
            entry.DiedAt = null;
            entry.DiedInPod = false;
        }

        if (ship is not null) entry.LastShip = ship;
    }
}
