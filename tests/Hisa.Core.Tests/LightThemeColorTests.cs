using Hisa.Core.Models;
using Hisa.Core.Theming;

namespace Hisa.Core.Tests;

/// <summary>Guards the readability of the built-in HISA Light palette (WCAG 2.x contrast ratios).</summary>
public sealed class LightThemeColorTests
{
    private static readonly ResolvedTheme Light = ThemeCatalog.Resolve(ThemeCatalog.BuiltIn(ThemeCatalog.Light));

    public static TheoryData<string, string, double> Pairs()
    {
        var data = new TheoryData<string, string, double>();
        foreach (var surface in new[] { "Surface.Application", "Surface.Primary", "Surface.Secondary", "Surface.Elevated",
                     "Surface.Input", "Surface.Menu", "Surface.Hover", "Surface.Selected", "Jabber.Window", "Jabber.Panel" })
            foreach (var text in new[] { "Text.Primary", "Text.Secondary", "Text.Muted", "Text.Link" })
                data.Add(text, surface, 4.5);
        // Checked toggles keep Fluent's white checked foreground, so the fill stays a deep accent like the buttons.
        foreach (var button in new[] { "Button.Primary", "Button.Hover", "Button.Pressed", "Accent.Primary",
                     "Button.Checked", "Button.CheckedHover", "Button.CheckedPressed" })
            data.Add("Text.OnAccent", button, 4.5);
        data.Add("Button.DangerText", "Button.Danger", 4.5);
        data.Add("Button.DangerText", "Button.DangerHover", 4.5);
        data.Add("Text.Selected", "Surface.Selected", 7);
        data.Add("Text.Primary", "Button.Secondary", 7);
        foreach (var status in new[] { "Success", "Info", "Warning", "Error", "Critical" })
            foreach (var surface in new[] { "Surface.Primary", "Surface.Secondary", "Jabber.Window", $"Status.{status}Surface" })
                data.Add("Status." + status, surface, 4.5);
        foreach (var key in new[] { "Accent.Primary", "Status.Friendly", "Status.Hostile", "Status.Neutral", "Jabber.Mention",
                     "Jabber.Fleet", "Jabber.Peacetime", "Jabber.Help", "Jabber.Highlight", "Jabber.Online", "Jabber.Away", "Jabber.Busy" })
            foreach (var surface in new[] { "Surface.Primary", "Jabber.Window", "Jabber.Panel" })
                data.Add(key, surface, 4.5);
        data.Add("Jabber.Offline", "Jabber.Panel", 3);
        foreach (var label in new[] { "Labels.Primary", "Labels.Secondary", "Labels.Region" })
            data.Add(label, "Map.Canvas", 4.5);
        data.Add("Connections.RouteText", "Connections.Route", 4.5);
        foreach (var type in new[] { "Fleet", "Peacetime", "Delve", "Locusts", "Beehive", "OptKrab", "Lineup", "Announce", "OptAll" })
        {
            data.Add($"Feed.{type}", $"Feed.{type}Surface", 4.5);
            data.Add($"Feed.{type}", "Jabber.Panel", 4.5);
            data.Add("Text.Primary", $"Feed.{type}Surface", 7);
        }
        data.Add("Focus.Ring", "Surface.Primary", 3);
        data.Add("Border.Strong", "Surface.Input", 3);
        foreach (var key in ThemeCatalog.Tokens.Keys.Where(key => key.Split('.')[0] is "Hostiles" or "Threat" or "Activity"
                     or "Overlay" or "Ansiblex" || key is "Map.Default" or "Map.Selected" or "Map.Hover" or "Map.Character"
                     or "Map.RegionSelected" or "Connections.Route" or "Connections.Range" or "Connections.Covered"
                     or "Connections.Skipped" or "Connections.Missing" or "Connections.Default" or "Connections.Constellation"
                     or "Connections.Region" or "Connections.CrossRegion" or "Connections.Ansiblex"))
            data.Add(key, "Map.Canvas", 3);
        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void LightPaletteMeetsContrast(string foreground, string background, double minimum) =>
        Assert.True(ThemeCatalog.Contrast(Light[foreground], Light[background]) >= minimum,
            $"{foreground} {Light[foreground]} on {background} {Light[background]}: " +
            $"{ThemeCatalog.Contrast(Light[foreground], Light[background]):F2}:1 < {minimum}:1");

    [Fact]
    public void AnsiblexZoneChipsReadOnTheLegend()
    {
        for (var zone = 1; zone <= 5; zone++)
            Assert.True(ThemeCatalog.Contrast(Light[$"Ansiblex.Zone{zone}"], Light["Surface.Primary"]) >= 3, $"zone {zone}");
    }

    [Fact]
    public void LightSurfacesStepTheSameWayAsDark()
    {
        // Light inverts the dark depth order: the frame is the darkest surface, popups and inputs the lightest.
        static double Lum(string hex) => ThemeCatalog.Contrast(hex, "#000000");
        Assert.True(Lum(Light["Surface.Application"]) < Lum(Light["Surface.Secondary"]));
        Assert.True(Lum(Light["Surface.Secondary"]) < Lum(Light["Surface.Primary"]));
        Assert.True(Lum(Light["Surface.Primary"]) < Lum(Light["Surface.Elevated"]));
        Assert.True(Lum(Light["Surface.Selected"]) < Lum(Light["Surface.Hover"]));
    }
}
