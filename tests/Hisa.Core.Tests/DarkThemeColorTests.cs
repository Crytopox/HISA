using Hisa.Core.Models;
using Hisa.Core.Theming;

namespace Hisa.Core.Tests;

/// <summary>Guards the readability of the built-in HISA Dark palette (WCAG 2.x contrast ratios).</summary>
public sealed class DarkThemeColorTests
{
    private static readonly ResolvedTheme Dark = ThemeCatalog.Resolve(ThemeCatalog.BuiltIn(ThemeCatalog.Dark));

    public static TheoryData<string, string, double> Pairs()
    {
        var data = new TheoryData<string, string, double>();
        foreach (var surface in new[] { "Surface.Primary", "Surface.Secondary", "Surface.Elevated", "Surface.Input",
                     "Surface.Hover", "Surface.Selected", "Jabber.Window", "Jabber.Panel" })
            foreach (var text in new[] { "Text.Primary", "Text.Secondary", "Text.Muted", "Text.Link" })
                data.Add(text, surface, 4.5);
        foreach (var button in new[] { "Button.Primary", "Button.Hover", "Button.Pressed", "Accent.Primary" })
            data.Add("Text.OnAccent", button, 4.5);
        data.Add("Button.DangerText", "Button.Danger", 4.5);
        foreach (var toggle in new[] { "Button.Checked", "Button.CheckedHover", "Button.CheckedPressed" })
            data.Add("Text.Primary", toggle, 4.5);
        data.Add("Button.DangerText", "Button.DangerHover", 4.5);
        foreach (var status in new[] { "Success", "Info", "Warning", "Error", "Critical" })
        {
            data.Add("Status." + status, "Surface.Primary", 4.5);
            data.Add("Status." + status, "Status." + status + "Surface", 4.5);
        }
        foreach (var key in new[] { "Accent.Primary", "Status.Friendly", "Status.Hostile", "Status.Neutral",
                     "Jabber.Mention", "Jabber.Fleet", "Jabber.Help", "Jabber.Offline" })
            data.Add(key, "Surface.Primary", 4.5);
        foreach (var label in new[] { "Labels.Primary", "Labels.Secondary", "Labels.Region" })
            data.Add(label, "Map.Canvas", 4.5);
        data.Add("Connections.RouteText", "Connections.Route", 4.5);
        foreach (var type in new[] { "Fleet", "Peacetime", "Delve", "Locusts", "Beehive", "OptKrab", "Lineup", "Announce", "OptAll" })
        {
            data.Add($"Feed.{type}", $"Feed.{type}Surface", 4.5);
            data.Add("Text.Primary", $"Feed.{type}Surface", 7);
        }
        data.Add("Focus.Ring", "Surface.Primary", 3);
        data.Add("Border.Strong", "Surface.Input", 3);
        foreach (var key in ThemeCatalog.Tokens.Keys.Where(key => key.Split('.')[0] is "Hostiles" or "Threat" or "Activity"
                     or "Overlay" or "Ansiblex" || key is "Map.Default" or "Map.Selected" or "Map.Hover"
                     or "Connections.Route" or "Connections.Range" or "Connections.Covered" or "Connections.Skipped"
                     or "Connections.Missing" or "Connections.Default" or "Connections.Constellation"
                     or "Connections.Region" or "Connections.CrossRegion"))
            data.Add(key, "Map.Canvas", 3);
        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void DarkPaletteMeetsContrast(string foreground, string background, double minimum) =>
        Assert.True(ThemeCatalog.Contrast(Dark[foreground], Dark[background]) >= minimum,
            $"{foreground} {Dark[foreground]} on {background} {Dark[background]}: " +
            $"{ThemeCatalog.Contrast(Dark[foreground], Dark[background]):F2}:1 < {minimum}:1");

    [Fact]
    public void AnsiblexZoneChipInkStaysReadable()
    {
        for (var zone = 1; zone <= 5; zone++)
            Assert.True(ThemeCatalog.Contrast(Dark[$"Ansiblex.Zone{zone}"], "#0D131D") >= 4.5, $"zone {zone}");
    }

    [Theory]
    [InlineData("Romeo", 327.255249, "#DD00AF")]
    [InlineData("juliet@capulet.lit", 209.410400, "#008392")]
    public void ConsistentColorMatchesXep0392Vectors(string input, double hue, string hex)
    {
        Assert.Equal(hue, ConsistentColor.Hue(input), 5);
        Assert.Equal(hex, ConsistentColor.Hex(input, 100, 50));
    }

    [Fact]
    public void ReadableColorOnlyMovesLightnessWhenNeeded()
    {
        var background = Dark["Jabber.Window"];
        Assert.Equal("#F7BC57", ReadableColor.Ensure("#F7BC57", background));
        var adjusted = ReadableColor.Ensure("#000080", background);
        Assert.True(ThemeCatalog.Contrast(adjusted, background) >= 4.5);
        Assert.True(ThemeCatalog.Contrast(adjusted, background) < 6, "adjustment should stop near the threshold");
    }
}
