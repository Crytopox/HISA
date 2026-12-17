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
        new("Surface.Application", "#081824", "#E7EFF4", "#0D131D", Simple: true),
        new("Surface.Primary", "#0D1F2D", "#F3F8FB", "#121A26", Simple: true),
        new("Surface.Secondary", "#102334", "#EAF2F7", "#101826", Simple: true),
        new("Surface.Elevated", "#152D40", "#FAFCFE", "#1A2536", Simple: true),
        new("Surface.Input", "#091925", "#FAFCFD", "#0D1420"),
        new("Surface.Menu", "#112638", "#F7FAFC", "#111926"),
        new("Surface.Hover", "#193447", "#DCEBF2", "#22344B"),
        new("Surface.Selected", "#1A3246", "#CBE6EF", "#2E4664"),
        new("Surface.Pressed", "#204154", "#BDDCE8", "#24476E"),
        new("Border.Subtle", "#1B3548", "#D2DFE7", "#243247"),
        new("Border.Default", "#2C485D", "#B6CAD6", "#263244"),
        new("Border.Strong", "#708EA6", "#607E91", "#5D83B5"),
        new("Text.Primary", "#EAF7FF", "#112B3D", "#D8E5F8", Simple: true),
        new("Text.Secondary", "#B5CAD7", "#334F63", "#C4D4EA", Simple: true),
        new("Text.Muted", "#90ABBE", "#496477", "#9FB5D1"),
        new("Text.Disabled", "#607C90", "#8499A8", "#6E829C"),
        new("Text.OnAccent", "#06131F", "#F3FAFF", "#EAF2FF"),
        new("Text.Link", "#67DFF3", "#00667B", "#65C4EF"),
        new("Text.Selected", "#F2FAFF", "#102B3A", "#EAF2FF"),
        new("Icon.Primary", "#D4EAF5", "#23475D", "#C9D9EE"),
        new("Icon.Secondary", "#95B4C7", "#496477", "#8FA5C4"),
        new("Accent.Primary", "#32D5EE", "#006A80", "#5EB8E8", Simple: true),
        new("Accent.Secondary", "#79B9F4", "#326B9D", "#7FA7E3", Simple: true),
        new("Button.Primary", "#32D5EE", "#006A80", "#24476E"),
        new("Button.Hover", "#56E1F4", "#00778B", "#2E5A88"),
        new("Button.Pressed", "#26B6D1", "#00566B", "#1D3B5C"),
        new("Button.Secondary", "#152D40", "#E2EDF3", "#1A2638"),
        new("Button.Danger", "#852D40", "#A62537", "#5C2830"),
        new("Button.DangerHover", "#9B394F", "#901E31", "#7A2E36"),
        new("Button.DangerText", "#FFF2F3", "#FFF5F6", "#FFD9DC"),
        new("Focus.Ring", "#59E1F7", "#006379", "#75C5F1"),
        new("Status.Success", "#5DDBAE", "#006649", "#7FD1A8"),
        new("Status.Info", "#80BFFF", "#175D98", "#5EB8E8"),
        new("Status.Warning", "#F3C46B", "#804A00", "#E8C547"),
        new("Status.Error", "#FF868B", "#A62537", "#FF8F8F"),
        new("Status.Critical", "#FF84C2", "#99115E", "#E0245E"),
        new("Status.Friendly", "#77B7FF", "#195DA5", "#3D8BFF"),
        new("Status.Neutral", "#A4BCCC", "#496477", "#98A6B8"),
        new("Status.Hostile", "#FF777A", "#AD2438", "#E04545"),
        new("Status.Unknown", "#8FA7BA", "#526A7B", "#98A6B8"),
        new("Status.SuccessSurface", "#103930", "#D2EDE3", "#19332F"),
        new("Status.WarningSurface", "#3A3020", "#F9EBCB", "#3A3228"),
        new("Status.ErrorSurface", "#412432", "#F8DFE1", "#3A2428"),
        new("Status.InfoSurface", "#18374D", "#D8EAF7", "#1A3550"),
        new("Status.CriticalSurface", "#422443", "#F4DFF2", "#39243D"),
        new("Alert.Card", "#F5102334", "#F5F3F8FB", "#D01A2232"),
        new("Alert.Stack", "#DA0D1F2D", "#E6EAF2F7", "#D2101826"),
        new("Alert.Panel", "#F5102334", "#F5F3F8FB", "#F2101724"),
        new("Jabber.Window", "#081824", "#E7EFF4", "#0E1520"),
        new("Jabber.Panel", "#102334", "#EAF2F7", "#101823"),
        new("Jabber.Sidebar", "#0D1F2D", "#F3F8FB", "#111926"),
        new("Jabber.Mention", "#51DBEF", "#006A80", "#5EB8E8"),
        new("Jabber.Fleet", "#EDB35C", "#915500", "#E0A05A"),
        new("Jabber.Peacetime", "#80B9E5", "#31698B", "#6BA3C8"),
        new("Jabber.Help", "#FF8585", "#A62537", "#E06060"),
        new("Jabber.Highlight", "#E8C76B", "#805800", "#E0C06A"),
        new("Jabber.Online", "#5DDBAE", "#006649", "#3DCF8E"),
        new("Jabber.Away", "#F3C46B", "#804A00", "#E0B35A"),
        new("Jabber.Busy", "#FF868B", "#A62537", "#E07070"),
        new("Jabber.Offline", "#8199AC", "#61798B", "#6B7789"),
        new("Jabber.ActiveTab", "#1A3246", "#CBE6EF", "#253F58"),
        new("Jabber.InactiveTab", "#102334", "#EAF2F7", "#151E2B"),
        new("Map.Canvas", "#06111B", "#DFEAF0", "#0D131D", Simple: true),
        new("Map.SelectionFill", "#3032D5EE", "#28006A80", "#223A6EA8"),
        new("Map.Grid", "#193447", "#C3D4DF", "#253044"),
        new("Map.Default", "#91B8CF", "#42647A", "#98A6B8"),
        new("Map.Outline", "#07131F", "#29475B", "#000000"),
        new("Map.Selected", "#FFD073", "#946000", "#E8B75E", Simple: true),
        new("Map.Hover", "#75DAF5", "#006C83", "#7CC8FF"),
        new("Map.RegionSelected", "#64CDBB", "#08786B", "#6BC1B5"),
        new("Map.Character", "#75E6B5", "#007653", "#6BC1B5"),
        new("Labels.Primary", "#EAF7FF", "#153449", "#EAF2FF", Simple: true),
        new("Labels.Secondary", "#9EBCCC", "#436276", "#9FB4D2"),
        new("Labels.Region", "#93BBD5", "#3D617A", "#8FA5C4"),
        new("Labels.Background", "#E6091925", "#EDF3F8FB", "#B5000000"),
        new("Labels.Tooltip", "#152D40", "#F7FAFC", "#1A2536"),
        new("Labels.Border", "#496A80", "#7E9BAD", "#3B5678"),
        new("Labels.Overlay", "#F0102334", "#F5F3F8FB", "#E6101722"),
        new("Labels.OverlayBorder", "#41647A", "#91AEBE", "#465365"),
        new("Connections.Default", "#405D72", "#7894A5", "#304762"),
        new("Connections.Constellation", "#547FA5", "#527C9D", "#4D6FA2"),
        new("Connections.Region", "#42968E", "#317D76", "#3E8A7E"),
        new("Connections.CrossRegion", "#AA79A8", "#8B5887", "#8E5C8A"),
        new("Connections.Highlight", "#A2D6F6", "#255E85", "#8CB3DD"),
        new("Connections.HighlightConstellation", "#86B9E7", "#255E85", "#7FA7E3"),
        new("Connections.HighlightRegion", "#73CEC0", "#13655A", "#63C2B2"),
        new("Connections.HighlightCrossRegion", "#D8A5D0", "#72326D", "#C28ABB"),
        new("Connections.Ansiblex", "#E8BD50", "#956300", "#E0BD3C"),
        new("Connections.AnsiblexActive", "#FFE18A", "#724900", "#FCDC73"),
        new("Connections.Route", "#32D5EE", "#00667B", "#63D3FF"),
        new("Connections.RouteText", "#06131F", "#F3FAFF", "#0D131D"),
        new("Connections.Range", "#70D9F4", "#006D88", "#6FD7F7"),
        new("Connections.Origin", "#EAF7FF", "#18394D", "#FFFFFF"),
        new("Connections.Covered", "#61D8A2", "#00704F", "#59D38C"),
        new("Connections.Skipped", "#FF8088", "#AF263B", "#FF6A6A"),
        new("Connections.Missing", "#D783E7", "#833B96", "#C567D6"),
        new("Hostiles.Low", "#E9D76D", "#8B7000", "#E6D86C"),
        new("Hostiles.Medium", "#F6A052", "#A65300", "#EE8639"),
        new("Hostiles.High", "#FF6068", "#BD2031", "#D90F13"),
        new("Hostiles.Extreme", "#F260B5", "#AD006D", "#DD008C"),
        new("Threat.Low", "#65CC9E", "#08734B", "#5FB88A"),
        new("Threat.Medium", "#E8C65A", "#886700", "#E8C547"),
        new("Threat.High", "#FF8956", "#AD470E", "#F2622E"),
        new("Threat.Critical", "#FF567F", "#B61043", "#E0245E"),
        new("Threat.Maximum", "#F458B9", "#930063", "#B0007A"),
        new("Threat.Trail", "#FF777A", "#AD2438", "#FF5A4E"),
        new("Activity.VeryLow", "#A4DDCF", "#A5CDC4", "#DDF6E6"),
        new("Activity.Low", "#72D693", "#56A876", "#A8E6A0"),
        new("Activity.Moderate", "#E8D86C", "#C3A627", "#F3E66E"),
        new("Activity.High", "#F59B45", "#D77422", "#F29B38"),
        new("Activity.Extreme", "#FF505B", "#C82835", "#FF2D2D"),
        new("Overlay.Electrical", "#60ADFF", "#226BB4", "#4AA8FF"),
        new("Overlay.Plasma", "#F16D65", "#B23D35", "#DE5B52"),
        new("Overlay.Gamma", "#F1A34A", "#9C590F", "#E69138"),
        new("Overlay.Exotic", "#75D4A9", "#237C59", "#78C5A0"),
        new("Overlay.Incursion", "#B594FF", "#7641AF", "#A77BFF"),
        new("Overlay.Ice", "#74CAFF", "#2477A6", "#58B9FF"),
        new("Overlay.Jove", "#65D97A", "#237E38", "#2ED436"),
        new("Overlay.Beacon", "#58E1F5", "#00778A", "#3EE0FF"),
        new("Overlay.Defender", "#6BA5FF", "#245EB6", "#4C8DFF"),
        new("Overlay.Attacker", "#FF7272", "#B32F35", "#E04545"),
        new("Overlay.Neutral", "#9FB6C8", "#526A7B", "#98A6B8"),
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
        new("Connections.Scale", "1", "1", "1", TokenKind.Number, 0.75, 1.5),
        new("Map.FillOpacity", "0.35", "0.24", "0.4", TokenKind.Number, 0, 0.6)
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
