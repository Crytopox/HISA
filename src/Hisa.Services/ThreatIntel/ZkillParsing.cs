using System.Globalization;
using System.Text.Json;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.Services.ThreatIntel;

/// <summary>Tolerant parsers for zKillboard and ESI payloads. Unknown or missing fields fall back to defaults.</summary>
public static class ZkillParsing
{
    public const int CynoGroupId = 658;
    public const int CovertCynoTypeId = 28646;
    public const int ScanProbeLauncherGroupId = 481;
    public const int DataMinerGroupId = 538;

    /// <summary>Common module type → group pairs, so most fits need no ESI type lookup.</summary>
    public static readonly IReadOnlyDictionary<int, int> KnownModuleGroups = new Dictionary<int, int>
    {
        [21096] = CynoGroupId, // Cynosural Field Generator I
        [CovertCynoTypeId] = CynoGroupId, // Covert Cynosural Field Generator I
        [52694] = CynoGroupId, // Industrial Cynosural Field Generator
        [17938] = ScanProbeLauncherGroupId, // Core Probe Launcher I
        [18635] = ScanProbeLauncherGroupId, // Expanded Probe Launcher I
        [28756] = ScanProbeLauncherGroupId, // Sisters Core Probe Launcher
        [28758] = ScanProbeLauncherGroupId, // Sisters Expanded Probe Launcher
        [22175] = DataMinerGroupId, // Data Analyzer I
        [22177] = DataMinerGroupId // Relic Analyzer I
    };

    public static ZkillCharacterStats? ParseStats(JsonElement root, DateTime nowUtc)
    {
        if (root.ValueKind != JsonValueKind.Object) return null;

        var activePvpKills = 0;
        if (root.TryGetProperty("activepvp", out var active) && active.ValueKind == JsonValueKind.Object
            && active.TryGetProperty("kills", out var activeKills) && activeKills.ValueKind == JsonValueKind.Object)
        {
            activePvpKills = Int(activeKills, "count");
        }

        var killsLast90 = 0;
        if (root.TryGetProperty("months", out var months) && months.ValueKind == JsonValueKind.Object)
        {
            var recentKeys = Enumerable.Range(0, 3)
                .Select(offset => nowUtc.AddMonths(-offset).ToString("yyyyMM", CultureInfo.InvariantCulture))
                .ToHashSet();
            foreach (var month in months.EnumerateObject())
            {
                if (recentKeys.Contains(month.Name) && month.Value.ValueKind == JsonValueKind.Object)
                {
                    killsLast90 += Int(month.Value, "shipsDestroyed");
                }
            }
        }

        var topShips = new List<ZkillTopEntry>();
        var topSystems = new List<ZkillTopEntry>();
        if (root.TryGetProperty("topLists", out var topLists) && topLists.ValueKind == JsonValueKind.Array)
        {
            foreach (var list in topLists.EnumerateArray())
            {
                if (list.ValueKind != JsonValueKind.Object || !list.TryGetProperty("values", out var values)
                    || values.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                switch (Str(list, "type"))
                {
                    case "shipType":
                        topShips.AddRange(values.EnumerateArray()
                            .Select(v => new ZkillTopEntry(Long(v, "shipTypeID"), Str(v, "shipName") ?? string.Empty, Int(v, "kills")))
                            .Where(e => e.Id > 0));
                        break;
                    case "solarSystem":
                        topSystems.AddRange(values.EnumerateArray()
                            .Select(v => new ZkillTopEntry(Long(v, "solarSystemID"), Str(v, "solarSystemName") ?? string.Empty, Int(v, "kills")))
                            .Where(e => e.Id > 0));
                        break;
                }
            }
        }

        var byHour = new int[24];
        if (root.TryGetProperty("activity", out var activity) && activity.ValueKind == JsonValueKind.Object)
        {
            foreach (var day in activity.EnumerateObject())
            {
                if (!int.TryParse(day.Name, out _) || day.Value.ValueKind != JsonValueKind.Object) continue;
                foreach (var hour in day.Value.EnumerateObject())
                {
                    if (int.TryParse(hour.Name, out var h) && h is >= 0 and < 24 && hour.Value.TryGetInt32(out var count))
                    {
                        byHour[h] += count;
                    }
                }
            }
        }

        return new ZkillCharacterStats
        {
            ShipsDestroyed = Int(root, "shipsDestroyed"),
            ShipsLost = Int(root, "shipsLost"),
            SoloKills = Int(root, "soloKills"),
            SoloLosses = Int(root, "soloLosses"),
            DangerRatio = Int(root, "dangerRatio"),
            GangRatio = Int(root, "gangRatio"),
            IskDestroyed = Double(root, "iskDestroyed"),
            ActivePvpKills = activePvpKills,
            KillsLast90Days = killsLast90,
            TopShips = topShips.Take(10).ToList(),
            TopSystems = topSystems.Take(10).ToList(),
            ActivityByHour = byHour
        };
    }

    public static IReadOnlyList<ZkillKillmailRef> ParseKillmailRefs(JsonElement root, bool losses)
    {
        if (root.ValueKind != JsonValueKind.Array) return [];
        var result = new List<ZkillKillmailRef>();
        foreach (var item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object) continue;
            var id = Long(item, "killmail_id");
            if (id <= 0 || !item.TryGetProperty("zkb", out var zkb) || zkb.ValueKind != JsonValueKind.Object) continue;
            var hash = Str(zkb, "hash");
            if (string.IsNullOrWhiteSpace(hash)) continue;
            var labels = zkb.TryGetProperty("labels", out var labelNode) && labelNode.ValueKind == JsonValueKind.Array
                ? labelNode.EnumerateArray().Where(l => l.ValueKind == JsonValueKind.String).Select(l => l.GetString()!).ToList()
                : [];
            result.Add(new ZkillKillmailRef
            {
                KillmailId = id,
                Hash = hash,
                IsLoss = losses,
                Solo = Bool(zkb, "solo"),
                Npc = Bool(zkb, "npc"),
                TotalValue = (decimal)Double(zkb, "totalValue"),
                Labels = labels
            });
        }

        return result;
    }

    public static CharacterPublicInfo ParseCharacter(string characterJson, string? historyJson, DateTime nowUtc)
    {
        using var document = JsonDocument.Parse(characterJson);
        var root = document.RootElement;
        DateTime? birthday = DateTime.TryParse(Str(root, "birthday"), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var b) ? b : null;
        double? security = root.TryGetProperty("security_status", out var sec) && sec.TryGetDouble(out var s) ? s : null;
        var allianceId = Long(root, "alliance_id");

        var recentChanges = 0;
        if (!string.IsNullOrWhiteSpace(historyJson))
        {
            try
            {
                using var history = JsonDocument.Parse(historyJson);
                if (history.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var entry in history.RootElement.EnumerateArray())
                    {
                        if (DateTime.TryParse(Str(entry, "start_date"), CultureInfo.InvariantCulture,
                                DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var start)
                            && start >= nowUtc.AddDays(-365))
                        {
                            recentChanges++;
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        return new CharacterPublicInfo
        {
            Name = Str(root, "name") ?? string.Empty,
            BirthdayUtc = birthday,
            SecurityStatus = security,
            CorporationId = Long(root, "corporation_id"),
            AllianceId = allianceId > 0 ? allianceId : null,
            RecentCorporationChanges = recentChanges
        };
    }

    /// <summary>Type ids of modules fitted in low/mid/high slots of the victim, for group resolution.</summary>
    public static IReadOnlyList<int> VictimFittedTypeIds(string killmailJson)
    {
        using var document = JsonDocument.Parse(killmailJson);
        if (!document.RootElement.TryGetProperty("victim", out var victim)
            || !victim.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return items.EnumerateArray()
            .Where(i => Int(i, "flag") is >= 11 and <= 34)
            .Select(i => Int(i, "item_type_id"))
            .Where(id => id > 0)
            .Distinct()
            .ToList();
    }

    /// <summary>Reduces an ESI killmail to what the classifier needs, from the profiled pilot's point of view.</summary>
    public static KillmailSummary? Summarize(
        string killmailJson, long characterId, Func<int, int?> shipGroupOfType, Func<int, int?> moduleGroupOfType)
    {
        using var document = JsonDocument.Parse(killmailJson);
        var root = document.RootElement;
        var id = Long(root, "killmail_id");
        if (id <= 0 || !root.TryGetProperty("victim", out var victim)) return null;

        var isLoss = Long(victim, "character_id") == characterId;
        var victimShip = NullableInt(victim, "ship_type_id");
        int? pilotShip = isLoss ? victimShip : null;
        var attackerGroups = new List<int>();
        var others = new List<long>();
        var attackerCount = 0;
        var blackOpsAttackers = 0;
        var capitalAttackers = 0;
        if (root.TryGetProperty("attackers", out var attackers) && attackers.ValueKind == JsonValueKind.Array)
        {
            foreach (var attacker in attackers.EnumerateArray())
            {
                attackerCount++;
                var attackerId = Long(attacker, "character_id");
                var ship = NullableInt(attacker, "ship_type_id");
                if (attackerId == characterId)
                {
                    pilotShip = ship ?? pilotShip;
                    continue;
                }

                if (ship is { } shipType && shipGroupOfType(shipType) is { } group)
                {
                    attackerGroups.Add(group);
                    if (EveShipGroups.IsDropBlackOps(shipType, group)) blackOpsAttackers++;
                    if (EveShipGroups.Capitals.Contains(group)) capitalAttackers++;
                }
                if (attackerId > 0) others.Add(attackerId);
            }
        }

        var fitted = new HashSet<int>();
        var fittedGroups = new HashSet<int>();
        if (isLoss && victim.TryGetProperty("items", out var items) && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (Int(item, "flag") is < 11 or > 34) continue;
                var typeId = Int(item, "item_type_id");
                fitted.Add(typeId);
                if (moduleGroupOfType(typeId) is { } g) fittedGroups.Add(g);
            }
        }

        DateTime.TryParse(Str(root, "killmail_time"), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time);
        return new KillmailSummary
        {
            KillmailId = id,
            TimeUtc = time,
            SystemId = Long(root, "solar_system_id"),
            IsLoss = isLoss,
            PilotShipTypeId = pilotShip,
            PilotShipGroupId = pilotShip is { } p ? shipGroupOfType(p) : null,
            AttackerCount = attackerCount,
            AttackerShipGroupIds = attackerGroups,
            BlackOpsAttackers = blackOpsAttackers,
            CapitalAttackers = capitalAttackers,
            OtherAttackerCharacterIds = isLoss ? [] : others,
            VictimFitCyno = fittedGroups.Contains(CynoGroupId),
            VictimFitCovertCyno = fitted.Contains(CovertCynoTypeId),
            VictimFitExploration = fittedGroups.Contains(ScanProbeLauncherGroupId) && fittedGroups.Contains(DataMinerGroupId),
            VictimShipTypeId = victimShip,
            VictimShipGroupId = victimShip is { } v ? shipGroupOfType(v) : null,
            VictimIsStructure = victimShip is { } vs && shipGroupOfType(vs) is { } vg && EveShipGroups.StructureGroups.Contains(vg)
        };
    }

    /// <summary>
    /// Reduces a killmail to who the pilot was flying with: total attackers, and attackers on their side (same alliance,
    /// or same corp when they have none), the pilot included. Null when the pilot isn't on the mail.
    /// </summary>
    public static RecentKillActivity? SummarizeActivity(string killmailJson, long characterId)
    {
        using var document = JsonDocument.Parse(killmailJson);
        var root = document.RootElement;
        var id = Long(root, "killmail_id");
        if (id <= 0 || !root.TryGetProperty("victim", out var victim)) return null;
        DateTime.TryParse(Str(root, "killmail_time"), CultureInfo.InvariantCulture,
            DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal, out var time);
        var attackers = root.TryGetProperty("attackers", out var a) && a.ValueKind == JsonValueKind.Array
            ? a.EnumerateArray().ToList()
            : [];
        var system = Long(root, "solar_system_id");
        if (Long(victim, "character_id") == characterId)
        {
            return new RecentKillActivity(id, time, system, attackers.Count, 1, IsLoss: true);
        }

        var self = attackers.FirstOrDefault(x => Long(x, "character_id") == characterId);
        if (self.ValueKind != JsonValueKind.Object) return null;
        var alliance = Long(self, "alliance_id");
        var corp = Long(self, "corporation_id");
        var allied = attackers.Count(x => alliance > 0 ? Long(x, "alliance_id") == alliance : corp > 0 && Long(x, "corporation_id") == corp);
        return new RecentKillActivity(id, time, system, attackers.Count, Math.Max(1, allied), IsLoss: false);
    }

    private static int Int(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? (v.TryGetInt32(out var i) ? i : (int)Math.Clamp(v.GetDouble(), int.MinValue, int.MaxValue))
            : 0;

    private static int? NullableInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.TryGetInt32(out var i) ? i : null;

    private static long Long(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            && v.TryGetInt64(out var l) ? l : 0;

    private static double Double(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number
            ? v.GetDouble() : 0;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    private static string? Str(JsonElement e, string name) =>
        e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String
            ? v.GetString() : null;
}
