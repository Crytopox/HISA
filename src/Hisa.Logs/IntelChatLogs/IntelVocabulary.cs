namespace Hisa.Logs.IntelChatLogs;

/// <summary>
/// Word lists that tell intel sightings apart from chatter. A word here is never
/// put forward as a one-word pilot name, and a typed run made mostly of these
/// words is read as a sentence, so no pilot names are taken from it.
/// </summary>
public static class IntelVocabulary
{
    /// <summary>Intel keywords and callouts. They also break a multi-word name span.</summary>
    public static IReadOnlySet<string> StopWords { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "in", "on", "at", "to", "from", "and", "with", "gate", "camp", "spike", "clear", "clr", "ctr", "nv", "neut", "neuts",
        "hostile", "hostiles", "reported", "report", "local", "intel", "up", "down", "got", "tackled", "tackle",
        "kos", "wtb", "wts", "where", "status", "shiptypes", "shiptype", "what", "many", "who", "how",
        "gc", "gatecamp", "wh", "k162", "wt", "warp", "out", "ts", "comms", "eyes", "point",
        "fleet", "gang", "bubble", "bubbles", "bubbled", "buble", "cyno", "blops", "no", "visual", "no-visual", "novisual",
        "safe", "off", "dock", "docked", "undock", "jump", "jumped", "jumping", "bridged", "bridge", "ess", "xl",
        "filaout", "fila", "filament", "left", "gone", "still", "now", "again", "possible", "scout", "dropper", "probe",
        "probes", "probing", "link", "solar", "system", "red", "reds", "neutral", "neutrals", "blue", "the", "a", "an",
        "is", "are", "was", "of", "for", "by", "or", "but", "not", "just", "also", "here", "there", "this", "that",
        "sry", "sorry", "thx", "ty", "thanks", "o7", "lol", "pls", "plz", "via", "ansi", "ansiblex", "keepstar",
        "fort", "astra", "athanor", "tatara", "raitaru", "azbel", "sotiyo", "metenox", "moon", "planet", "belt",
        "anom", "site", "sig", "hole", "dscan", "d-scan", "grid", "ping", "dead", "kill", "loss", "fight",
        "engaged", "engaging", "combat", "inbound", "outbound", "heading", "headed", "moving", "coming", "going",
        "towards", "toward", "direction", "dir", "side", "near", "inside", "outside", "min", "mins", "minutes", "sec",
        "cloaky", "cloak", "cloaked", "afk", "ratting", "ratter", "ratters", "mining", "miner", "miners", "hunting",
        "camping", "camped", "roam", "roaming", "doing", "done", "nothing", "something",
        "everyone", "anyone", "someone", "all", "them", "they", "their", "he", "she", "it", "its", "his", "her",
        "we", "us", "our", "you", "your", "i", "im", "me", "my", "be", "been", "have", "has", "had", "will", "would",
        "can", "could", "should", "need", "needs", "want", "wanted", "if", "so", "then", "than", "when", "why",
        "which", "while", "only", "very", "more", "less", "some", "any", "one", "two", "three", "few", "lot", "lots",
        "like", "about", "into", "onto", "over", "under", "back", "home", "around", "after", "before", "behind",
        "ahead", "same", "other", "another", "new", "old", "big", "small", "large", "full", "empty", "open", "closed",
        "closing", "stop", "stopped", "stolen", "robbing", "intrusion", "hitting", "attacking", "shooting", "killing",
        "deal", "know", "think", "see", "seen", "saw", "looks", "look", "looking", "watch", "careful", "aware",
        "awware", "yes", "yep", "yea", "yeah", "nope", "ok", "okay", "maybe", "unknown", "unstable", "wormhole",
        "exit", "entrance", "thera", "turnur", "direct", "theres", "drones", "drone", "player", "name", "ship", "ships", "pilot", "pilots",
        "sabres", "dictor", "enemy", "enemies", "friendlies", "pos", "structure", "citadel", "station",
        "tower", "spotted", "sitting", "parked", "logged", "logoff", "logout", "online",
        "offline", "warped", "warping", "landed", "landing", "align", "aligned", "spawn", "spawned", "cov", "covops",
        "covert", "hunt", "chase", "chasing", "run", "running", "ran", "flew", "fly", "flying", "came", "come",
        "went", "go", "get", "getting", "take", "taking", "took", "make", "made", "give", "let", "keep", "try",
        "trying", "prepare", "income", "incoming", "isk", "nano", "armor", "shield", "lvl", "level", "t1", "t2", "t3",
        "fc", "dps", "logi", "tackler", "web", "scram", "neuting", "jammed", "jams", "hk", "hq", "ihub",
        "tcu", "sov", "timer", "timers", "entosis", "hack", "hacking", "relic", "data", "drill", "upwell"
    };

    /// <summary>Words that, as the last token or anywhere, mark a question rather than a sighting.</summary>
    public static IReadOnlySet<string> QueryWords { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "status", "status?", "anyone?", "who?", "what?", "where?", "how?"
    };

    /// <summary>Leading words of trade ads and other non-intel posts.</summary>
    public static IReadOnlySet<string> AdvertWords { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "wts", "wtb", "selling", "buying", "recruiting", "lf", "lfg"
    };

    /// <summary>Words that, right after a number, make it the whole hostile count ("14 hostiles").</summary>
    public static IReadOnlySet<string> HostileCountNouns { get; } = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "hostile", "hostiles", "neut", "neuts", "neutral", "neutrals", "red", "reds", "enemies", "enemy", "pilots", "guys", "people"
    };

    public static bool IsStopWord(string token) => StopWords.Contains(token);
}
