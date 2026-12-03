using Hisa.Core.Models;

namespace Hisa.Logs.IntelChatLogs;

/// <summary>
/// Shorthand and common misspellings of hull names used in intel chat, and
/// the generic class words ("frigs", "bc", "interceptors") that name a ship class
/// rather than a hull.
/// </summary>
public static class IntelShipAliases
{
    public static IReadOnlyDictionary<string, string> Default { get; } = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        ["kiki"] = "kikimora",
        ["iki"] = "ikitursa",
        ["stileto"] = "stiletto",
        ["stilleto"] = "stiletto",
        ["stilletto"] = "stiletto",
        ["steletto"] = "stiletto",
        ["hurrican"] = "hurricane",
        ["pod"] = "capsule",
        ["exeq"] = "exequror",
        ["cerb"] = "cerberus",
        ["retri"] = "retribution",
        ["sythe"] = "scythe",
        ["trasher"] = "thrasher",
        ["porp"] = "porpoise",
        ["bni"] = "brutix navy issue",
        ["eni"] = "exequror navy issue",
        ["cni"] = "caracal navy issue",
        ["oni"] = "osprey navy issue",
        ["vni"] = "vexor navy issue",
        ["sac"] = "sacrilege",
        ["mael"] = "maelstrom",
        ["drek"] = "drekavac",
        ["scorp"] = "scorpion",
        ["scorp navy"] = "scorpion navy issue",
        ["stab"] = "stabber",
        ["staber"] = "stabber",
        ["strat"] = "stratios",
        ["ceno"] = "cenotaph",
        ["maled"] = "malediction",
        ["buzz"] = "buzzard",
        ["lacheses"] = "lachesis",
        ["megatthron"] = "megathron",
        ["mega"] = "megathron",
        ["methamorphosis"] = "metamorphosis",
        ["nado"] = "tornado",
        ["cane"] = "hurricane",
        ["vaga"] = "vagabond",
        ["cyna"] = "cynabal",
        ["tfi"] = "tornado fleet issue",
        ["sfi"] = "stabber fleet issue",
        ["hfi"] = "hurricane fleet issue",
        ["cfi"] = "cyclone fleet issue",
        ["tornado fleet"] = "tornado fleet issue",
        ["stabber fleet"] = "stabber fleet issue",
        ["cyclone fleet"] = "cyclone fleet issue",
        ["hurricane fleet"] = "hurricane fleet issue",
        ["comet"] = "federation navy comet"
    };

    /// <summary>Generic class words. These name a class, not a hull.</summary>
    public static IReadOnlyDictionary<string, IntelShipClass> ClassWords { get; } = new Dictionary<string, IntelShipClass>(StringComparer.OrdinalIgnoreCase)
    {
        ["frig"] = IntelShipClass.Frigate,
        ["frigs"] = IntelShipClass.Frigate,
        ["frigate"] = IntelShipClass.Frigate,
        ["frigates"] = IntelShipClass.Frigate,
        ["ceptor"] = IntelShipClass.Frigate,
        ["ceptors"] = IntelShipClass.Frigate,
        ["interceptor"] = IntelShipClass.Frigate,
        ["interceptors"] = IntelShipClass.Frigate,
        ["inty"] = IntelShipClass.Frigate,
        ["inties"] = IntelShipClass.Frigate,
        ["dessie"] = IntelShipClass.Destroyer,
        ["dessies"] = IntelShipClass.Destroyer,
        ["destroyer"] = IntelShipClass.Destroyer,
        ["destroyers"] = IntelShipClass.Destroyer,
        ["dictor"] = IntelShipClass.Destroyer,
        ["dictors"] = IntelShipClass.Destroyer,
        ["cruiser"] = IntelShipClass.Cruiser,
        ["cruisers"] = IntelShipClass.Cruiser,
        ["hac"] = IntelShipClass.Cruiser,
        ["hacs"] = IntelShipClass.Cruiser,
        ["hictor"] = IntelShipClass.Cruiser,
        ["hictors"] = IntelShipClass.Cruiser,
        ["recon"] = IntelShipClass.Cruiser,
        ["recons"] = IntelShipClass.Cruiser,
        ["bc"] = IntelShipClass.Battlecruiser,
        ["bcs"] = IntelShipClass.Battlecruiser,
        ["battlecruiser"] = IntelShipClass.Battlecruiser,
        ["battlecruisers"] = IntelShipClass.Battlecruiser,
        ["bs"] = IntelShipClass.Battleship,
        ["battleship"] = IntelShipClass.Battleship,
        ["battleships"] = IntelShipClass.Battleship,
        ["carrier"] = IntelShipClass.Capital,
        ["carriers"] = IntelShipClass.Capital,
        ["dread"] = IntelShipClass.Capital,
        ["dreads"] = IntelShipClass.Capital,
        ["fax"] = IntelShipClass.Capital,
        ["capital"] = IntelShipClass.Capital,
        ["capitals"] = IntelShipClass.Capital,
        ["caps"] = IntelShipClass.Capital,
        ["supers"] = IntelShipClass.Supercapital,
        ["titan"] = IntelShipClass.Titan,
        ["titans"] = IntelShipClass.Titan,
        ["rorq"] = IntelShipClass.IndustrialCommand,
        ["industrial"] = IntelShipClass.Industrial,
        ["hauler"] = IntelShipClass.Industrial,
        ["haulers"] = IntelShipClass.Industrial,
        ["freighter"] = IntelShipClass.Freighter,
        ["freighters"] = IntelShipClass.Freighter,
        ["jf"] = IntelShipClass.Freighter,
        ["frt"] = IntelShipClass.Freighter,
        ["barge"] = IntelShipClass.MiningBarge,
        ["barges"] = IntelShipClass.MiningBarge,
        ["shuttle"] = IntelShipClass.Shuttle
    };

    /// <summary>Resolves an alias to its hull name, or returns the input unchanged.</summary>
    public static string Canonicalize(string name, IReadOnlyDictionary<string, string>? extra = null)
    {
        var key = (name ?? string.Empty).Trim();
        if (extra is not null && extra.TryGetValue(key, out var fromExtra))
        {
            return fromExtra;
        }

        return Default.TryGetValue(key, out var canonical) ? canonical : key;
    }
}
