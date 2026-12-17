using Avalonia.Media;
using Hisa.Core.Models;
using Hisa.Core.Theming;

namespace Hisa.App;

/// <summary>
/// XEP-0392 nickname colors, which come from outside the theme. Brushes are long-lived like <see cref="ThemeResources.Brush"/> and are
/// recolored in place when the theme changes, so rendered transcripts follow without a rebuild.
/// </summary>
internal static class XmppColors
{
    // HSLuv saturation and lightness for XEP-0392. Equal HSLuv lightness gives every hue the same
    // perceived brightness; 70/75 lands near 8:1 on the dark Jabber surfaces without going neon.
    private const double DarkSaturation = 75, DarkLightness = 70;
    private const double LightSaturation = 80, LightLightness = 42;
    private const int MaxCached = 4096;

    private static readonly Dictionary<string, SolidColorBrush> Nicks = new(StringComparer.Ordinal);

    public static IBrush Nick(string nick)
    {
        lock (Nicks)
        {
            if (Nicks.TryGetValue(nick, out var brush)) return brush;
            brush = new SolidColorBrush(Color.Parse(NickHex(nick, ThemeResources.Current)));
            if (Nicks.Count < MaxCached) Nicks.Add(nick, brush);
            return brush;
        }
    }

    public static void Refresh(ResolvedTheme theme)
    {
        lock (Nicks)
            foreach (var (nick, brush) in Nicks) brush.Color = Color.Parse(NickHex(nick, theme));
    }

    internal static string NickHex(string nick, ResolvedTheme theme) => Readable(theme.Light
        ? ConsistentColor.Hex(nick, LightSaturation, LightLightness)
        : ConsistentColor.Hex(nick, DarkSaturation, DarkLightness), theme);

    // Checked against both Jabber surfaces so a color stays readable in the transcript and the sidebars.
    private static string Readable(string hex, ResolvedTheme theme) =>
        ReadableColor.Ensure(ReadableColor.Ensure(hex, theme["Jabber.Window"]), theme["Jabber.Panel"]);
}
