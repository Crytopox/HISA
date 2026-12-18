using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hisa.Core.Models;

namespace Hisa.Core.Theming;

public static class ThemeCatalog
{
    public const string Dark = "hisa-dark", Light = "hisa-light", Legacy = "hisa-legacy";
    public const int MaxBytes = 256 * 1024;
    public static readonly IReadOnlyList<string> Bases = [Dark, Light, Legacy];
    public static ThemeDefinition BuiltIn(string id) =>
        new(1, id switch { Dark => "HISA Dark", Light => "HISA Light", Legacy => "HISA Legacy",
            _ => throw new InvalidDataException("Unknown base theme.") }, id, new());

    public static readonly IReadOnlyDictionary<string, ThemeToken> Tokens = new ThemeToken[]
    {
        new("Surface.Application", "#060D15", "#E7EFF4", "#0D131D", Simple: true),
        new("Surface.Primary", "#0A121D", "#F3F8FB", "#121A26", Simple: true),
        new("Surface.Secondary", "#0E1622", "#EAF2F7", "#101826", Simple: true),
        new("Surface.Elevated", "#151F2C", "#FAFCFE", "#1A2536", Simple: true),
        new("Surface.Input", "#060B14", "#FAFCFD", "#0D1420"),
        new("Surface.Menu", "#111A26", "#F7FAFC", "#111926"),
        new("Surface.Hover", "#1B2635", "#DCEBF2", "#22344B"),
        new("Surface.Selected", "#1F2C46", "#CBE6EF", "#2E4664"),
        new("Surface.Pressed", "#233452", "#BDDCE8", "#24476E"),
        new("Border.Subtle", "#1D2734", "#D2DFE7", "#243247"),
        new("Border.Default", "#3B495B", "#B6CAD6", "#263244"),
        new("Border.Strong", "#6B7C92", "#607E91", "#5D83B5"),
        new("Text.Primary", "#E9EFF6", "#112B3D", "#D8E5F8", Simple: true),
        new("Text.Secondary", "#C3CDD9", "#334F63", "#C4D4EA", Simple: true),
        new("Text.Muted", "#9DA9B8", "#496477", "#9FB5D1"),
        new("Text.Disabled", "#636D7A", "#8499A8", "#6E829C"),
        new("Text.OnAccent", "#060C19", "#F3FAFF", "#EAF2FF"),
        new("Text.Link", "#92BDFB", "#00667B", "#65C4EF"),
        new("Text.Selected", "#F0F6FC", "#102B3A", "#EAF2FF"),
        new("Icon.Primary", "#CED9E5", "#23475D", "#C9D9EE"),
        new("Icon.Secondary", "#9BA9BB", "#496477", "#8FA5C4"),
        new("Accent.Primary", "#7AA1E9", "#006A80", "#5EB8E8", Simple: true),
        new("Accent.Secondary", "#7BB9E5", "#326B9D", "#7FA7E3", Simple: true),
        new("Button.Primary", "#6C93DA", "#006A80", "#24476E"),
        new("Button.Hover", "#7BA3EB", "#00778B", "#2E5A88"),
        new("Button.Pressed", "#5E82C5", "#00566B", "#1D3B5C"),
        new("Button.Secondary", "#151F2C", "#E2EDF3", "#1A2638"),
        new("Button.Danger", "#8F2F36", "#A62537", "#5C2830"),
        new("Button.DangerHover", "#A43A41", "#901E31", "#7A2E36"),
        new("Button.Checked", "#325392", "#006A80", "#5EB8E8"),
        new("Button.CheckedHover", "#3C60A3", "#00778B", "#75C5F1"),
        new("Button.CheckedPressed", "#2B4984", "#00566B", "#4FA3D1"),
        new("Button.DangerText", "#FFF4F4", "#FFF5F6", "#FFD9DC"),
        new("Focus.Ring", "#91B7FE", "#006379", "#75C5F1"),
        new("Status.Success", "#5BD295", "#006649", "#7FD1A8"),
        new("Status.Info", "#7ABDEB", "#175D98", "#5EB8E8"),
        new("Status.Warning", "#F7BC57", "#804A00", "#E8C547"),
        new("Status.Error", "#F57373", "#A62537", "#FF8F8F"),
        new("Status.Critical", "#EB71B0", "#99115E", "#E0245E"),
        new("Status.Friendly", "#70AAF5", "#195DA5", "#3D8BFF"),
        new("Status.Neutral", "#A9B6C4", "#496477", "#98A6B8"),
        new("Status.Hostile", "#F26A64", "#AD2438", "#E04545"),
        new("Status.Unknown", "#909DAB", "#526A7B", "#98A6B8"),
        new("Status.SuccessSurface", "#0D291A", "#D2EDE3", "#19332F"),
        new("Status.WarningSurface", "#2D200A", "#F9EBCB", "#3A3228"),
        new("Status.ErrorSurface", "#361919", "#F8DFE1", "#3A2428"),
        new("Status.InfoSurface", "#0B2536", "#D8EAF7", "#1A3550"),
        new("Status.CriticalSurface", "#331926", "#F4DFF2", "#39243D"),
        new("Alert.Card", "#F50E1622", "#F5F3F8FB", "#D01A2232"),
        new("Alert.Stack", "#DA0A121D", "#E6EAF2F7", "#D2101826"),
        new("Alert.Panel", "#F50E1622", "#F5F3F8FB", "#F2101724"),
        new("Jabber.Window", "#060D15", "#E7EFF4", "#0E1520"),
        new("Jabber.Panel", "#0E1622", "#EAF2F7", "#101823"),
        new("Jabber.Sidebar", "#0A121D", "#F3F8FB", "#111926"),
        new("Jabber.Mention", "#80A7F0", "#006A80", "#5EB8E8"),
        new("Jabber.Fleet", "#79CB97", "#915500", "#E0A05A"),
        new("Jabber.Peacetime", "#7CBEED", "#31698B", "#6BA3C8"),
        new("Jabber.Help", "#F57373", "#A62537", "#E06060"),
        new("Jabber.Highlight", "#E9C769", "#805800", "#E0C06A"),
        new("Jabber.Online", "#5BD295", "#006649", "#3DCF8E"),
        new("Jabber.Away", "#F7BC57", "#804A00", "#E0B35A"),
        new("Jabber.Busy", "#F57373", "#A62537", "#E07070"),
        new("Jabber.Offline", "#7A8490", "#61798B", "#6B7789"),
        new("Jabber.ActiveTab", "#1F2C46", "#CBE6EF", "#253F58"),
        new("Jabber.InactiveTab", "#0E1622", "#EAF2F7", "#151E2B"),
        new("Feed.Fleet", "#79CB97", "#915500", "#E0A05A"),
        new("Feed.FleetSurface", "#102317", "#F9EBCB", "#3A3228"),
        new("Feed.Peacetime", "#7CBEED", "#31698B", "#6BA3C8"),
        new("Feed.PeacetimeSurface", "#0E202C", "#D8EAF7", "#1A3550"),
        new("Feed.Delve", "#F57373", "#A62537", "#E06060"),
        new("Feed.DelveSurface", "#361919", "#F8DFE1", "#3A2428"),
        new("Feed.Locusts", "#EC96C7", "#99115E", "#E0245E"),
        new("Feed.LocustsSurface", "#2A1722", "#F4DFF2", "#39243D"),
        new("Feed.Beehive", "#C7B75B", "#804A00", "#E8C547"),
        new("Feed.BeehiveSurface", "#221E0A", "#F9EBCB", "#3A3228"),
        new("Feed.OptKrab", "#ECA467", "#804A00", "#E8C547"),
        new("Feed.OptKrabSurface", "#2A1A0C", "#F9EBCB", "#3A3228"),
        new("Feed.Lineup", "#69C8C8", "#915500", "#E0A05A"),
        new("Feed.LineupSurface", "#092323", "#F9EBCB", "#3A3228"),
        new("Feed.Announce", "#B5ABF2", "#334F63", "#C4D4EA"),
        new("Feed.AnnounceSurface", "#1E1B2E", "#D8EAF7", "#1A3550"),
        new("Feed.OptAll", "#ABB7C6", "#61798B", "#6B7789"),
        new("Feed.OptAllSurface", "#1A1E24", "#EAF2F7", "#101826"),
        new("Map.Canvas", "#080F18", "#DFEAF0", "#0D131D", Simple: true),
        new("Map.SelectionFill", "#307AA1E9", "#28006A80", "#223A6EA8"),
        new("Map.Grid", "#182230", "#C3D4DF", "#253044"),
        new("Map.Default", "#8D9399", "#42647A", "#98A6B8"),
        new("Map.Outline", "#03060D", "#29475B", "#000000"),
        new("Map.Selected", "#FEC766", "#946000", "#E8B75E", Simple: true),
        new("Map.Hover", "#9AC4FB", "#006C83", "#7CC8FF"),
        new("Map.RegionSelected", "#66CCBA", "#08786B", "#6BC1B5"),
        new("Map.Character", "#66DC9E", "#007653", "#6BC1B5"),
        new("Labels.Primary", "#E9EFF6", "#153449", "#EAF2FF", Simple: true),
        new("Labels.Secondary", "#ADBDCE", "#436276", "#9FB4D2"),
        new("Labels.Region", "#9AB8D3", "#3D617A", "#8FA5C4"),
        new("Labels.Background", "#E6060B14", "#EDF3F8FB", "#B5000000"),
        new("Labels.Tooltip", "#151F2C", "#F7FAFC", "#1A2536"),
        new("Labels.Border", "#4C5C71", "#7E9BAD", "#3B5678"),
        new("Labels.Overlay", "#F00E1622", "#F5F3F8FB", "#E6101722"),
        new("Labels.OverlayBorder", "#415166", "#91AEBE", "#465365"),
        new("Connections.Default", "#5D6D80", "#7894A5", "#304762"),
        new("Connections.Constellation", "#628AC5", "#527C9D", "#4D6FA2"),
        new("Connections.Region", "#3DA99B", "#317D76", "#3E8A7E"),
        new("Connections.CrossRegion", "#BA7ABE", "#8B5887", "#8E5C8A"),
        new("Connections.Highlight", "#AEDCFF", "#255E85", "#8CB3DD"),
        new("Connections.HighlightConstellation", "#8EC7FF", "#255E85", "#7FA7E3"),
        new("Connections.HighlightRegion", "#6AE6D3", "#13655A", "#63C2B2"),
        new("Connections.HighlightCrossRegion", "#F4B4F7", "#72326D", "#C28ABB"),
        new("Connections.Ansiblex", "#E7BA54", "#956300", "#E0BD3C"),
        new("Connections.AnsiblexActive", "#FADC7D", "#724900", "#FCDC73"),
        new("Connections.Route", "#71CDFC", "#00667B", "#63D3FF"),
        new("Connections.RouteText", "#050C19", "#F3FAFF", "#0D131D"),
        new("Connections.Range", "#74C6F0", "#006D88", "#6FD7F7"),
        new("Connections.Origin", "#E9EFF6", "#18394D", "#FFFFFF"),
        new("Connections.Covered", "#5FD598", "#00704F", "#59D38C"),
        new("Connections.Skipped", "#F57373", "#AF263B", "#FF6A6A"),
        new("Connections.Missing", "#C588E0", "#833B96", "#C567D6"),
        new("Ansiblex.Zone1", "#2BE263", "#3DDC97", "#3DDC97"),
        new("Ansiblex.Zone2", "#2EE6FF", "#4C9AFF", "#4C9AFF"),
        new("Ansiblex.Zone3", "#FDE836", "#F5C06A", "#F5C06A"),
        new("Ansiblex.Zone4", "#FF8F0B", "#F08A3C", "#F08A3C"),
        new("Ansiblex.Zone5", "#F9343C", "#E85D5D", "#E85D5D"),
        new("Hostiles.Low", "#E8D66B", "#8B7000", "#E6D86C"),
        new("Hostiles.Medium", "#FC9E47", "#A65300", "#EE8639"),
        new("Hostiles.High", "#F75C61", "#BD2031", "#D90F13"),
        new("Hostiles.Extreme", "#E65FB3", "#AD006D", "#DD008C"),
        new("Threat.Low", "#67CC9A", "#08734B", "#5FB88A"),
        new("Threat.Medium", "#E8C35A", "#886700", "#E8C547"),
        new("Threat.High", "#F8834A", "#AD470E", "#F2622E"),
        new("Threat.Critical", "#F1577A", "#B61043", "#E0245E"),
        new("Threat.Maximum", "#DE5DB9", "#930063", "#B0007A"),
        new("Threat.Trail", "#F26A64", "#AD2438", "#FF5A4E"),
        new("Activity.VeryLow", "#8EE0CE", "#A5CDC4", "#DDF6E6"),
        new("Activity.Low", "#75D78D", "#56A876", "#A8E6A0"),
        new("Activity.Moderate", "#E8D66B", "#C3A627", "#F3E66E"),
        new("Activity.High", "#F99B44", "#D77422", "#F29B38"),
        new("Activity.Extreme", "#F8535A", "#C82835", "#FF2D2D"),
        new("Overlay.Electrical", "#5B9EFF", "#226BB4", "#4AA8FF"),
        new("Overlay.Plasma", "#F56056", "#B23D35", "#DE5B52"),
        new("Overlay.Gamma", "#FFA03A", "#9C590F", "#E69138"),
        new("Overlay.Exotic", "#41DCA5", "#237C59", "#78C5A0"),
        new("Overlay.Incursion", "#AD81FE", "#7641AF", "#A77BFF"),
        new("Overlay.Ice", "#70DBFE", "#2477A6", "#58B9FF"),
        new("Overlay.Jove", "#61DC6B", "#237E38", "#2ED436"),
        new("Overlay.Beacon", "#EC69DE", "#00778A", "#3EE0FF"),
        new("Overlay.Defender", "#5B9EFF", "#245EB6", "#4C8DFF"),
        new("Overlay.Attacker", "#F75D5C", "#B32F35", "#E04545"),
        new("Overlay.Neutral", "#BDC5CE", "#526A7B", "#98A6B8"),
        new("Typography.Family", "Inter", "Inter", "Inter", TokenKind.Font, Simple: true),
        new("Typography.Size", "12", "12", "12", TokenKind.Number, 11, 15, true),
        new("Typography.Weight", "400", "400", "400", TokenKind.Weight),
        new("Jabber.Family", "Inter", "Inter", "Inter", TokenKind.Font, Simple: true),
        new("Jabber.Size", "13", "13", "13", TokenKind.Number, 11, 18, true),
        new("Labels.Family", "Inter", "Inter", "Inter", TokenKind.Font),
        new("Labels.Size", "10", "10", "10", TokenKind.Number, 9, 13),
        new("Labels.SecondarySize", "10", "10", "10", TokenKind.Number, 9, 12),
        new("Labels.TooltipSize", "11", "11", "11", TokenKind.Number, 10, 15),
        new("Button.Radius", "4", "4", "4", TokenKind.Number, 0, 8),
        new("Border.Width", "1", "1", "1", TokenKind.Number, 1, 2),
        new("Connections.Scale", "1.3", "1", "1", TokenKind.Number, 0.75, 1.5),
        new("Map.FillOpacity", "0.42", "0.24", "0.4", TokenKind.Number, 0, 0.6)
    }.ToDictionary(t => t.Key);

    public static bool Valid(ThemeToken token, string? value) => value is { Length: > 0 and <= 80 } && token.Kind switch
    {
        TokenKind.Font => Regex.IsMatch(value, @"\A[\p{L}\p{N}][\p{L}\p{M}\p{N} _-]*\z"),
        TokenKind.Weight => value is "400" or "500" or "600" or "700",
        TokenKind.Number => double.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture,
            out var n) && n >= token.Min && n <= token.Max,
        _ => Regex.IsMatch(value, token.Dark.Length == 9 ? @"\A#[0-9a-fA-F]{8}\z" : @"\A#[0-9a-fA-F]{6}\z")
    };

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false, WriteIndented = true, MaxDepth = 16,
        AllowDuplicateProperties = false, UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow
    };

    public static ThemeDefinition Parse(byte[] bytes)
    {
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Theme exceeds 256 KiB.");
        var theme = JsonSerializer.Deserialize<ThemeDefinition>(bytes, Json) ?? throw new InvalidDataException("Empty theme.");
        Validate(theme);
        return theme;
    }

    public static byte[] Export(ThemeDefinition theme)
    {
        Validate(theme);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(theme, Json);
        if (bytes.Length > MaxBytes) throw new InvalidDataException("Theme exceeds 256 KiB.");
        return bytes;
    }

    public static void Validate(ThemeDefinition theme)
    {
        if (theme.SchemaVersion != 1 || !Bases.Contains(theme.BaseTheme))
            throw new InvalidDataException("Unsupported theme version or base.");
        if (string.IsNullOrWhiteSpace(theme.Name) || theme.Name.Length > 64 || theme.Name.Any(char.IsControl)
            || theme.Description?.Length > 512 || theme.Overrides is null)
            throw new InvalidDataException("Invalid theme name, description or overrides.");
        foreach (var (key, value) in theme.Overrides)
        {
            if (Tokens.TryGetValue(key, out var token) ? !Valid(token, value) :
                !Regex.IsMatch(key, @"\A[A-Za-z][A-Za-z0-9.]{0,79}\z") || value is null ||
                !Regex.IsMatch(value, @"\A(#[0-9a-fA-F]{6,8}|[A-Za-z0-9 _.-]{1,80})\z"))
                throw new InvalidDataException($"Invalid theme property: {key}.");
        }
    }

    public static ResolvedTheme Resolve(ThemeDefinition theme)
    {
        Validate(theme);
        var light = theme.BaseTheme == Light;
        var values = Tokens.Values.ToDictionary(t => t.Key, t => theme.BaseTheme == Legacy ? t.Legacy : light ? t.Light : t.Dark);
        foreach (var (key, value) in theme.Overrides)
            if (Tokens.ContainsKey(key)) values[key] = value;

        void Derive(string source, string target, string? mix = null, double amount = 0)
        {
            if (theme.Overrides.ContainsKey(source) && !theme.Overrides.ContainsKey(target))
                values[target] = mix == null ? values[source] : Mix(values[source], mix, amount);
        }
        Derive("Accent.Primary", "Button.Primary");
        Derive("Accent.Primary", "Focus.Ring");
        Derive("Accent.Primary", "Text.Link");
        Derive("Accent.Primary", "Button.Hover", "#FFFFFF", light ? 0.05 : 0.24);
        Derive("Accent.Primary", "Button.Pressed", "#000000", 0.18);
        Derive("Accent.Secondary", "Status.Info");
        Derive("Surface.Application", "Jabber.Window");
        Derive("Surface.Primary", "Jabber.Sidebar");
        Derive("Surface.Secondary", "Jabber.Panel");
        Derive("Surface.Secondary", "Surface.Hover", values["Text.Primary"], 0.09);
        Derive("Surface.Secondary", "Surface.Selected", values["Accent.Primary"], 0.16);
        Derive("Surface.Elevated", "Surface.Menu");
        Derive("Surface.Elevated", "Button.Secondary");
        Derive("Text.Secondary", "Text.Muted", values["Surface.Primary"], 0.2);
        if (!theme.Overrides.ContainsKey("Text.OnAccent") &&
            (theme.Overrides.ContainsKey("Button.Primary") || theme.Overrides.ContainsKey("Accent.Primary")))
            values["Text.OnAccent"] = Contrast(values["Button.Primary"], "#06131F") >
                Contrast(values["Button.Primary"], "#F3FAFF") ? "#06131F" : "#F3FAFF";
        return new(light, values.AsReadOnly());
    }

    private static double Linear(string hex, int i)
    {
        var s = Convert.ToByte(hex.Substring(hex.Length - 6 + i * 2, 2), 16) / 255d;
        return s <= 0.04045 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
    }

    private static string Mix(string a, string b, double amount)
    {
        string Channel(int i)
        {
            var linear = Linear(a, i) * (1 - amount) + Linear(b, i) * amount;
            var s = linear <= 0.0031308 ? linear * 12.92 : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055;
            return ((byte)Math.Round(s * 255)).ToString("X2");
        }
        return "#" + Channel(0) + Channel(1) + Channel(2);
    }

    public static double Contrast(string a, string b)
    {
        static double L(string h) => 0.2126 * Linear(h, 0) + 0.7152 * Linear(h, 1) + 0.0722 * Linear(h, 2) + 0.05;
        var x = L(a);
        var y = L(b);
        return Math.Max(x, y) / Math.Min(x, y);
    }
}
