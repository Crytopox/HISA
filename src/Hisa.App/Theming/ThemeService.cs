using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Styling;
using Hisa.Core.Models;
using Hisa.Core.Abstractions;
using Hisa.Core.Theming;
using Hisa.Rendering.Controls;
using Hisa.Services.Theming;
using Microsoft.Extensions.Logging;

namespace Hisa.App;

internal sealed class ThemeService(ThemeRepository repository, ILogger<ThemeService> logger, ISettingsService settings)
{
    private const string PlacementKey = "Window.Themes.Placement";
    public Task<WindowPlacementState?> PlacementAsync() => settings.GetAsync<WindowPlacementState>(PlacementKey);
    public async Task SavePlacementAsync(WindowPlacementState placement)
    {
        try { await settings.SetAsync(PlacementKey, placement); }
        catch (Exception ex) { logger.LogWarning(ex, "Could not save theme window placement"); }
    }

    public string ActiveId { get; private set; } = ThemeCatalog.Dark;
    public ThemeRepository Repository => repository;
    public string? Warning { get; private set; }

    public async Task InitializeAsync()
    {
        try
        {
            var saved = await repository.CurrentAsync();
            Apply(saved.Id, saved.Revision ?? ThemeCatalog.BuiltIn(saved.Id));
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Could not load appearance");
            Warning = "The selected theme could not be loaded. Using HISA Dark.";
            Apply(ThemeCatalog.Dark, ThemeCatalog.BuiltIn(ThemeCatalog.Dark));
        }
    }

    public async Task ActivateAsync(ThemeEntry entry)
    {
        ThemeCatalog.Validate(entry.Definition);
        await repository.SelectAsync(entry);
        Apply(entry.Id, entry.Definition);
        Warning = null;
    }

    private void Apply(string id, ThemeDefinition theme)
    {
        var app = Application.Current!;
        var resolved = ThemeResources.ResolveFonts(ThemeCatalog.Resolve(theme));
        var old = ThemeResources.Current;
        var changed = resolved.Values.Keys.Where(k => old[k] != resolved[k]).ToArray();
        var mapChanged = ThemeResources.AffectsMap(changed);
        app.RequestedThemeVariant = resolved.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        ThemeResources.Publish(app.Resources, resolved, mapChanged);
        ActiveId = id;
        if (app.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        foreach (var window in desktop.Windows.ToArray())
        {
            if (window is MainWindow { DataContext: MainWindowViewModel vm } && changed.Any(k => k.StartsWith("Hostiles.")))
                vm.RefreshHostileTheme(refreshCards: true);
            if (window is XmppWindow jabber)
                jabber.RefreshTheme(changed.Any(k => k is "Jabber.Size" or "Jabber.Family"));
            if (window is not ThemesWindow) window.InvalidateVisual();
        }
    }
}

// Long-lived brushes are for controls built in C# (notably Jabber runs). A preview
// always gets a separate dictionary and never touches these references.
internal static class ThemeResources
{
    public static ResolvedTheme Current { get; private set; } = ThemeCatalog.Resolve(ThemeCatalog.BuiltIn(ThemeCatalog.Dark));
    private static readonly Dictionary<(string Key, double Opacity), SolidColorBrush> Shared = new();

    public static IBrush Brush(string key, double opacity = 1)
    {
        lock (Shared)
        {
            if (!Shared.TryGetValue((key, opacity), out var brush))
                Shared.Add((key, opacity), brush = new SolidColorBrush(Color.Parse(Current[key]), opacity));
            return brush;
        }
    }

    public static ResolvedTheme ResolveFonts(ResolvedTheme theme)
    {
        var values = new Dictionary<string, string>(theme.Values);
        foreach (var key in new[] { "Typography.Family", "Jabber.Family", "Labels.Family" })
            if (values[key] != "Inter" && !FontManager.Current.SystemFonts.Any(f =>
                    string.Equals(f.Name, values[key], StringComparison.OrdinalIgnoreCase)))
                values[key] = "Inter";
        return new(theme.Light, values.AsReadOnly());
    }

    public static FontFamily Font(string name) => new(name == "Inter" ? "fonts:Inter#Inter" : name);

    public static (FontFamily Family, double Size) JabberTypography(XmppDisplayPreferences preferences)
    {
        if (preferences.FollowTheme) return (Font(Current["Jabber.Family"]), Current.Number("Jabber.Size"));
        return (Font(string.IsNullOrWhiteSpace(preferences.FontFamily) ? "Inter" : preferences.FontFamily),
            Math.Clamp(preferences.MessageFontSize, 11, 18));
    }

    public static void Publish(IResourceDictionary resources, ResolvedTheme theme, bool mapChanged)
    {
        Current = theme;
        lock (Shared)
            foreach (var (key, brush) in Shared) brush.Color = Color.Parse(theme[key.Key]);
        XmppColors.Refresh(theme);
        Populate(resources, theme, mapChanged);
    }

    public static bool AffectsMap(IEnumerable<string> keys) => keys.Any(key =>
        key.Split('.')[0] is "Map" or "Connections" or "Labels" or "Threat" or "Overlay" or "Activity"
        || key is "Status.Friendly" or "Status.Error" or "Status.Warning" or "Status.Success" or "Status.Info"
            or "Status.Critical" or "Status.ErrorSurface" or "Status.WarningSurface" or "Status.CriticalSurface"
            or "Surface.Primary" or "Surface.Selected" or "Surface.Hover" or "Surface.Elevated"
            or "Surface.Input" or "Text.Primary" or "Text.Secondary"
            or "Border.Strong" or "Border.Default");

    public static void Populate(IResourceDictionary resources, ResolvedTheme theme, bool mapChanged = true)
    {
        foreach (var token in ThemeCatalog.Tokens.Values)
        {
            var key = token.Key;
            object value = token.Kind switch
            {
                TokenKind.Font => Font(theme[key]),
                TokenKind.Number => theme.Number(key),
                TokenKind.Weight => (FontWeight)theme.Number(key),
                _ => new SolidColorBrush(Color.Parse(theme[key]))
            };
            if (resources.TryGetValue(key, out var previous) && previous is SolidColorBrush old && value is SolidColorBrush brush)
            {
                if (old.Color != brush.Color) old.Color = brush.Color;
            }
            else if (!Equals(previous, value)) resources[key] = value;
        }
        resources["ControlRadius"] = new CornerRadius(theme.Number("Button.Radius"));
        resources["ControlStroke"] = new Thickness(theme.Number("Border.Width"));
        resources["CheckBoxCheckBackgroundFillChecked"] = resources["Accent.Primary"];
        resources["CheckBoxCheckGlyphForegroundChecked"] = resources["Text.OnAccent"];
        resources["TextControlPlaceholderForeground"] = resources["Text.Muted"];
        resources["TextControlForeground"] = resources["Text.Primary"];
        resources["TextControlBackground"] = resources["Surface.Input"];
        resources["TextControlBackgroundPointerOver"] = resources["Surface.Hover"];
        resources["TextControlBackgroundFocused"] = resources["Surface.Input"];
        resources["TextControlBorderBrushFocused"] = resources["Focus.Ring"];
        resources["SystemAccentColor"] = Color.Parse(theme["Accent.Primary"]);
        resources["SystemControlHighlightAccentBrush"] = resources["Accent.Primary"];
        // Checked toggles (map mode, toolbar toggles) get their own fill instead of Fluent's accent-derived one.
        resources["ToggleButtonBackgroundChecked"] = resources["Button.Checked"];
        resources["ToggleButtonBackgroundCheckedPointerOver"] = resources["Button.CheckedHover"];
        resources["ToggleButtonBackgroundCheckedPressed"] = resources["Button.CheckedPressed"];
        resources["TextControlSelectionHighlightColor"] = resources["Surface.Selected"];
        resources["SystemControlFocusVisualPrimaryBrush"] = resources["Focus.Ring"];
        resources["SystemControlForegroundBaseHighBrush"] = resources["Text.Primary"];
        // Gradient stops take a Color, not a brush: the map legend blends two zone colors.
        for (var zone = 1; zone <= 5; zone++)
            resources[$"Ansiblex.Zone{zone}.Color"] = Color.Parse(theme[$"Ansiblex.Zone{zone}"]);
        if (mapChanged || !resources.ContainsKey("Map.Appearance"))
            resources["Map.Appearance"] = new MapControl.MapRenderTheme(theme);
    }

    public static HostileColorSettings Hostiles(HostileColorSettings personal, ResolvedTheme theme) =>
        !personal.FollowTheme ? personal : new()
        {
            FollowTheme = true, LowMaxHostiles = personal.LowMaxHostiles, MediumMaxHostiles = personal.MediumMaxHostiles,
            HighMaxHostiles = personal.HighMaxHostiles, LowColorHex = theme["Hostiles.Low"],
            MediumColorHex = theme["Hostiles.Medium"], HighColorHex = theme["Hostiles.High"],
            AboveHighColorHex = theme["Hostiles.Extreme"]
        };
}
