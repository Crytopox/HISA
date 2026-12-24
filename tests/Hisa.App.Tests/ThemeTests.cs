using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.Theming;
using Hisa.Rendering.Controls;
using Hisa.Services.Theming;
using Microsoft.Extensions.Logging.Abstractions;

namespace Hisa.App.Tests;

public sealed class ThemeTests
{
    [AvaloniaFact]
    public void BuiltInsResolveAndExplicitOverridesWin()
    {
        foreach (var id in ThemeCatalog.Bases)
        {
            var theme = ThemeCatalog.BuiltIn(id);
            var baseline = ThemeCatalog.Resolve(theme);
            foreach (var token in ThemeCatalog.Tokens.Values) Assert.True(ThemeCatalog.Valid(token, baseline[token.Key]), token.Key);
            foreach (var text in new[] { "Text.Primary", "Text.Secondary", "Text.Link", "Text.Muted" })
            foreach (var surface in new[] { "Surface.Primary", "Surface.Input", "Surface.Selected" })
                Assert.True(ThemeCatalog.Contrast(baseline[text], baseline[surface]) >= 4.5, $"{id} · {text} on {surface}");
            theme.Overrides["Accent.Primary"] = "#FFCC88";
            theme.Overrides["Button.Hover"] = "#345678";
            theme.Overrides["Future.Component"] = "#123456";
            var copy = ThemeCatalog.Parse(ThemeCatalog.Export(theme));
            var resolved = ThemeCatalog.Resolve(copy);
            Assert.Equal("#FFCC88", resolved["Button.Primary"]);
            Assert.Equal("#345678", resolved["Button.Hover"]);
            Assert.Equal(baseline["Map.Canvas"], resolved["Map.Canvas"]);
            Assert.DoesNotContain("Future.Component", resolved.Values.Keys);
            var personal = new HostileColorSettings { HighColorHex = "#112233" };
            Assert.Same(personal, ThemeResources.Hostiles(personal, resolved));
            Assert.Equal(resolved["Hostiles.High"], ThemeResources.Hostiles(new() { FollowTheme = true }, resolved).HighColorHex);
        }
    }

    [AvaloniaFact]
    public void InvalidAppearanceDataIsRejected()
    {
        var theme = ThemeCatalog.BuiltIn(ThemeCatalog.Dark);
        foreach (var (key, value) in new[] { ("Labels.Size", "NaN"), ("Typography.Family", "file:///a.ttf"),
            ("Surface.Primary", "#00000000"), ("Jabber.Size", "30"), ("Future.Token", "{Binding Secret}") })
            Assert.Throws<InvalidDataException>(() => ThemeCatalog.Resolve(theme with { Overrides = new() { [key] = value } }));
        Assert.Throws<InvalidDataException>(() => ThemeCatalog.Parse(new byte[ThemeCatalog.MaxBytes + 1]));
        Assert.Throws<System.Text.Json.JsonException>(() => ThemeCatalog.Parse(
            """{"schemaVersion":1,"schemaVersion":1,"name":"x","baseTheme":"hisa-dark","overrides":{}}"""u8.ToArray()));
    }

    [AvaloniaFact]
    public async Task PreviewIsScopedAndSaveDoesNotActivateDraft()
    {
        var directory = Directory.CreateTempSubdirectory("hisa-themes-");
        var settings = new Settings();
        var repo = new ThemeRepository(settings, directory.FullName);
        var service = new ThemeService(repo, NullLogger<ThemeService>.Instance, settings);
        var themes = await repo.ListAsync();
        var editor = new ThemesWindow(service);
        try
        {
            await service.ActivateAsync(themes[0]);
            editor.Show();
            Dispatcher.UIThread.RunJobs();
            var library = editor.FindControl<ListBox>("Library")!;
            library.SelectedIndex = 1;
            Dispatcher.UIThread.RunJobs();
            editor.UpdateLayout();
            if (Environment.GetEnvironmentVariable("HISA_THEME_PREVIEWS") is { } output)
            {
                var tabs = editor.FindControl<TabControl>("PreviewTabs")!;
                foreach (var (index, tab, file) in new[] { (1,0,"editor"), (0,1,"dark-map"), (2,1,"legacy-map"), (1,1,"light-map") })
                {
                    library.SelectedIndex = index;
                    tabs.SelectedIndex = tab;
                    Dispatcher.UIThread.RunJobs();
                    editor.UpdateLayout();
                    using var image = new Avalonia.Media.Imaging.RenderTargetBitmap(new PixelSize(1040, 700));
                    image.Render(editor);
                    using var stream = File.Create(Path.Combine(output, file + ".png"));
                    image.Save(stream, new Avalonia.Media.Imaging.PngBitmapEncoderOptions());
                }
            }
            var preview = editor.FindControl<ThemeVariantScope>("Preview")!;
            Assert.Equal(ThemeVariant.Light, preview.ActualThemeVariant);
            Assert.Equal(ThemeVariant.Dark, Application.Current!.ActualThemeVariant);
            Assert.NotSame(Application.Current.Resources["Map.Appearance"], preview.Resources["Map.Appearance"]);
            Assert.Same(preview.Resources["Map.Appearance"], editor.FindControl<MapControl>("Sample")!.Appearance);
            void Click(string control) => editor.FindControl<Button>(control)!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Click("DuplicateButton");
            Dispatcher.UIThread.RunJobs();
            var customCanvas = editor.FindControl<StackPanel>("Rows")!.GetVisualDescendants().OfType<TextBox>()
                .Single(t => t.Text == "#EDF2F6");
            customCanvas.Text = "#ABCDEF";
            Dispatcher.UIThread.RunJobs();
            await Task.Delay(120, TestContext.Current.CancellationToken);
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(Color.Parse("#ABCDEF"), ((ISolidColorBrush)preview.Resources["Map.Canvas"]!).Color);
            Assert.Equal(ThemeCatalog.Tokens["Map.Canvas"].Dark, ThemeResources.Current["Map.Canvas"]);
            Click("DiscardButton");
            Assert.Equal(3, library.ItemCount);
            var custom = new ThemeEntry(Guid.NewGuid().ToString("N"), new(1,"Polar",ThemeCatalog.Light,new()), false);
            await repo.SaveAsync(custom);
            await service.ActivateAsync(custom);
            var draft = custom.Definition.Copy();
            draft.Overrides["Map.Canvas"] = "#ABCDEF";
            await repo.SaveAsync(custom with { Definition = draft });
            await service.InitializeAsync();
            Assert.Equal("#EDF2F6", ThemeResources.Current["Map.Canvas"]);
            Assert.Equal(ThemeVariant.Light, Application.Current.ActualThemeVariant);
            Assert.Equal(Color.Parse("#182230"), ((ISolidColorBrush)editor.Foreground!).Color);
            repo.Delete(custom.Id);
            await service.InitializeAsync();
            Assert.Equal(ThemeCatalog.Dark, service.ActiveId);
            Assert.NotNull(service.Warning);
        }
        finally
        {
            editor.Close();
            await service.ActivateAsync(themes[0]);
            directory.Delete(true);
        }
    }

    private sealed class Settings : ISettingsService
    {
        private readonly Dictionary<string,object?> _data = new();
        public Task<T?> GetAsync<T>(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(_data.TryGetValue(key, out var value) ? (T?)value : default);
        public Task SetAsync<T>(string key, T value, CancellationToken cancellationToken = default)
        {
            _data[key] = value;
            return Task.CompletedTask;
        }
    }
}
