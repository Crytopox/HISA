# Export a compact threat-replay fixture from a HISA database (opened read-only).
import sqlite3, datetime, sys, json, collections
dbpath, sdepath, out = sys.argv[1:4]
REGIONS = {10000006: "Wicked Creek", 10000008: "Scalding Pass", 10000009: "Insmother"}
sde = sqlite3.connect(f"file:{sdepath}?mode=ro", uri=True)
systems = {r[0] for r in sde.execute(f"select solarSystemID from mapSolarSystems where regionID in ({','.join(map(str, REGIONS))})")}
db = sqlite3.connect(f"file:{dbpath}?mode=ro", uri=True)
def ms(s): return int(datetime.datetime.fromisoformat(s).replace(tzinfo=datetime.timezone.utc).timestamp() * 1000)
lo, hi = ms("2026-12-12T18:30:00"), ms("2026-12-12T23:00:00")
hist = lo - 3 * 86400_000
db.execute("create temp table sys(id integer primary key)")
db.executemany("insert into sys values (?)", [(s,) for s in systems])

scols = ["Stamp", "CharacterId", "Name", "SystemId", "SystemName", "Source", "ReportKey", "ShipTypeId", "ReportedCount",
         "KillmailId", "IsVictim", "Reporter", "KillmailRole", "AlliedCount"]
sightings = [list(r) for r in db.execute(f"select {','.join(scols)} from HostileSighting where Stamp between ? and ? and SystemId in sys order by Stamp, Id", (lo, hi))]
pcols = ["Stamp", "KillmailId", "CharacterId", "Name", "CorporationId", "AllianceId", "ShipTypeId", "IsVictim", "SystemId"]
participants = [list(r) for r in db.execute(f"select {','.join(pcols)} from KillmailParticipant where Stamp between ? and ? and SystemId in sys order by Stamp, KillmailId, CharacterId", (lo, hi))]

chars = {r[1] for r in sightings if r[1]} | {r[2] for r in participants}
db.execute("create temp table c(id integer primary key)")
db.executemany("insert into c values (?)", [(x,) for x in chars])
# A co-sighting has no system: it belongs to the report at its stamp. In the window, keep the reports seen in these regions.
stamps = {(r[0], r[5]) for r in sightings}

def cosightings(where, args, keep):
    rows = collections.defaultdict(lambda: collections.defaultdict(list))
    for a, b, st, src in db.execute(f"select CharacterA, CharacterB, Stamp, Source from HostileCoSighting where {where} and CharacterA in c and CharacterB in c order by Stamp, CharacterA, CharacterB", args):
        if keep(st, src): rows[(st, src)][a].append(b)
    sizes = {}
    for (st, src) in rows:
        sizes[(st, src)] = db.execute("select count(distinct ch) from (select CharacterA ch from HostileCoSighting where Stamp=? and Source=? union all select CharacterB from HostileCoSighting where Stamp=? and Source=?)", (st, src, st, src)).fetchone()[0]
    return [[st, src, sizes[(st, src)], [[a, bs] for a, bs in adj.items()]] for (st, src), adj in rows.items()]

window = cosightings("Stamp between ? and ?", (lo, hi), lambda st, src: (st, src) in stamps)
history = cosightings("Stamp >= ? and Stamp < ?", (hist, lo), lambda st, src: True)

drop = {"TopSystems", "ActivityByHour", "Stats"}
profiles = []
for (v,) in db.execute("select Value from PilotProfileCache where CharacterId in c"):
    p = json.loads(v)
    profiles.append({k: x for k, x in p.items() if k not in drop})

doc = {
    "description": "Real threat-intel data from 2026-12-12 18:30-23:00 UTC in Wicked Creek, Scalding Pass and Insmother (HISA DB export): "
                   "a ~150-pilot Kikimora fleet of one alliance fought in KZFV-4 (21:31-21:35), 2-KPW6 (21:47) and 1V-LI2 (21:51). "
                   "Times are unix milliseconds. coSightings are per report: [stamp, source, size in the full DB, [[a, [b...]]...]]; "
                   "history holds the co-sightings among the same pilots in the 72h before the window, so crews form as they did live.",
    "regions": list(REGIONS.values()),
    "windowStartUtc": lo, "windowEndUtc": hi, "nowUtc": ms("2026-12-12T21:56:00"),
    "sightingColumns": scols, "sightings": sightings,
    "participantColumns": pcols, "participants": participants,
    "coSightings": window, "history": history,
    "profiles": profiles,
}
with open(out, "w", encoding="utf-8") as f:
    json.dump(doc, f, separators=(",", ":"), ensure_ascii=False)
print(len(sightings), "sightings;", len(participants), "participants;", len(window), "window reports,",
      sum(len(bs) for r in window for _, bs in r[3]), "pairs;", len(history), "history reports,",
      sum(len(bs) for r in history for _, bs in r[3]), "pairs;", len(profiles), "profiles")
