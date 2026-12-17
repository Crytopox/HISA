using Avalonia;
using Microsoft.Extensions.DependencyInjection;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using Hisa.Core.Models;
using Hisa.Core.Theming;
using Hisa.Services.Theming;

namespace Hisa.App;

public partial class ThemesWindow : Window
{
    private readonly ThemeService _service;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private readonly HashSet<string> _warnings = [];
    private readonly HashSet<string> _errors = [];
    private readonly Dictionary<string, TextBox> _inputs = [];
    private ResolvedTheme? _previewTheme;
    private List<ThemeEntry> _entries = [];
    private ThemeEntry? _entry;
    private ThemeDefinition _draft = ThemeCatalog.BuiltIn(ThemeCatalog.Dark);
    private bool _changing = true, _dirty, _compactPreview, _busy;
    private static readonly FilePickerFileType ThemeFile = new("HISA theme") { Patterns = ["*.json"] };

    public ThemesWindow() : this(Program.Host!.Services.GetRequiredService<ThemeService>()) { }

    internal ThemesWindow(ThemeService service)
    {
        _service = service;
        InitializeComponent();
        Base.ItemsSource = ThemeCatalog.Bases.Select(id => ThemeCatalog.BuiltIn(id).Name).ToArray();
        Group.ItemsSource = new[] { "All groups" }.Concat(ThemeCatalog.Tokens.Values.Select(t => t.Group).Distinct()).ToArray();
        Group.SelectedIndex = 0;
        BuildSample();
        _timer.Tick += (_, _) => UpdatePreview();
        SizeChanged += (_, _) => ArrangeColumns();
        Opened += async (_, _) => await RunAsync(async () =>
        {
            if (await service.PlacementAsync() is { } saved)
            {
                var restored = IntelHistoryPlacement.Restore(saved, Screens.All.Select(s =>
                    new IntelHistoryScreen(s.DisplayName, s.WorkingArea, s.Scaling, s.IsPrimary)).ToArray(), 1040, 700);
                Width = restored.Width;
                Height = restored.Height;
                Position = new(restored.PositionX, restored.PositionY);
            }
            _entries = await service.Repository.ListAsync();
            Select(_entries.FirstOrDefault(e => e.Id == service.ActiveId) ?? _entries[0]);
        });
        Closed += (_, _) => _timer.Stop();
        Closing += async (_, e) =>
        {
            if (_busy && e.CloseReason == WindowCloseReason.WindowClosing) { e.Cancel = true; return; }
            if (!_dirty || e.CloseReason != WindowCloseReason.WindowClosing)
            {
                if (WindowState == WindowState.Normal)
                    _ = service.SavePlacementAsync(new() { Width = Bounds.Width, Height = Bounds.Height,
                        PositionX = Position.X, PositionY = Position.Y, WindowState = "Normal" });
                return;
            }
            e.Cancel = true;
            if (await Confirm("Discard unsaved theme changes?")) { _dirty = false; Close(); }
        };
    }

    private void BuildSample()
    {
        MapNode Node(int id, string name, int x, int y, double sec) => new()
        {
            Id = id, Name = name, X = .12 + x * .0065, Y = .13 + y * .0071, Security = sec, RegionId = id == 6 ? 2 : 1,
            ConstellationId = id < 4 ? 1 : 2, HasNpcStation = id == 5
        };
        MapLink Link(int from, int to) => new() { FromId = from, ToId = to };
        Sample.Graph = new MapGraph
        {
            Nodes = [Node(1, "J-2KQ", 0, 15, 0.9), Node(2, "V-L7T", 42, 0, 0.4),
                Node(3, "M-OEE8", 35, 45, -0.2), Node(4, "L-K3V", 70, 74, 0.6),
                Node(5, "B-Z1E", 10, 94, 0.3), Node(6, "F-4NV", 88, 25, 0.1)],
            Links = [Link(1,2), Link(1,3), Link(2,3), Link(3,4), Link(3,5), Link(4,5), Link(4,6), Link(2,6)]
        };
        Sample.AnsiblexLinks = new[] { Link(3,6) };
        Sample.JumpRouteNodeIds = new long[] { 1,3,4 };
        Sample.SelectedNodeId = 3;
        Sample.CharacterPresenceCountsByNodeId = new Dictionary<long, int> { [5] = 2 };
        Sample.IntelHostileScoresByNodeId = new Dictionary<long, int> { [6] = 12 };
    }

    private void ArrangeColumns()
    {
        var compact = Bounds.Width < 940;
        PreviewToggle.IsVisible = compact;
        PreviewToggle.Content = _compactPreview ? "Show editor" : "Show preview";
        Editor.IsVisible = !compact || !_compactPreview;
        PreviewColumn.IsVisible = !compact || _compactPreview;
        Grid.SetColumn(PreviewColumn, compact ? 1 : 2);
        Workspace.ColumnDefinitions[2].Width = compact ? new GridLength(0) : GridLength.Star;
    }

    private void TogglePreview(object? sender, RoutedEventArgs e)
    {
        _compactPreview = !_compactPreview;
        ArrangeColumns();
    }

    private async Task RunAsync(Func<Task> action)
    {
        if (_busy) return;
        _busy = true;
        Workspace.IsEnabled = SaveButton.IsEnabled = ApplyButton.IsEnabled = DiscardButton.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { Notice.Text = ex.Message; }
        finally
        {
            _busy = false;
            Workspace.IsEnabled = true;
            SaveButton.IsEnabled = _entry is { BuiltIn: false };
            ApplyButton.IsEnabled = DiscardButton.IsEnabled = _entry is not null;
        }
    }

    private void Select(ThemeEntry entry)
    {
        _changing = true;
        _entry = entry;
        _draft = entry.Definition.Copy();
        _dirty = !_entries.Contains(entry);
        _errors.Clear();
        Library.ItemsSource = _dirty ? _entries.Append(entry).ToList() : _entries;
        Library.SelectedItem = entry;
        Active.Text = "Applied   " + _entries.FirstOrDefault(t => t.Id == _service.ActiveId)?.Definition.Name;
        ThemeName.Text = _draft.Name;
        ThemeName.IsReadOnly = entry.BuiltIn;
        Base.SelectedIndex = ThemeCatalog.Bases.ToList().IndexOf(_draft.BaseTheme);
        Base.IsEnabled = SaveButton.IsEnabled = ResetButton.IsEnabled = !entry.BuiltIn;
        DeleteButton.IsEnabled = !entry.BuiltIn && !_dirty;
        Group.SelectedIndex = FilterMode.SelectedIndex = 0;
        Search.Text = "";
        Notice.Text = entry.BuiltIn ? "Duplicate to customize." : "Save keeps changes in the library. Apply activates them.";
        _changing = false;
        UpdatePreview();
        BuildRows();
    }

    private async void SelectTheme(object? sender, SelectionChangedEventArgs e)
    {
        if (_changing || Library.SelectedItem is not ThemeEntry next || next == _entry) return;
        if (_dirty && !await Confirm("Discard unsaved changes and switch themes?"))
        {
            _changing = true;
            Library.SelectedItem = _entry;
            _changing = false;
            return;
        }
        Select(next);
    }

    private void Rename(object? sender, TextChangedEventArgs e)
    {
        if (_changing || _entry is not { BuiltIn: false } || ThemeName.Text == _draft.Name) return;
        _draft = _draft with { Name = ThemeName.Text ?? "" };
        _dirty = true;
    }

    private void ChangeBase(object? sender, SelectionChangedEventArgs e)
    {
        if (_changing || _entry is not { BuiltIn: false } || Base.SelectedIndex < 0) return;
        _draft = _draft with { BaseTheme = ThemeCatalog.Bases[Base.SelectedIndex] };
        _dirty = true;
        UpdatePreview();
        BuildRows();
    }

    private void Filter(object? sender, RoutedEventArgs e)
    {
        if (!_changing && _entry != null)
        {
            if (sender == Group && Group.SelectedIndex > 0) Advanced.IsChecked = true;
            BuildRows();
        }
    }

    private ResolvedTheme ResolveDraft() => ThemeCatalog.Resolve(_draft with { Name = "Preview" });

    private void BuildRows()
    {
        _inputs.Clear();
        Rows.Children.Clear();
        if (_errors.Count > 0) Notice.Text = "Invalid entries reverted to their last valid values.";
        _errors.Clear();
        var values = ResolveDraft();
        var group = Group.SelectedItem as string;
        ResetGroupButton.IsEnabled = Group.SelectedIndex > 0 && _entry?.BuiltIn == false;
        foreach (var token in ThemeCatalog.Tokens.Values)
        {
            var key = token.Key;
            var modified = _draft.Overrides.ContainsKey(key);
            if ((Advanced.IsChecked != true && !token.Simple && FilterMode.SelectedIndex == 0 && string.IsNullOrWhiteSpace(Search.Text))
                || (Group.SelectedIndex > 0 && token.Group != group)
                || !key.Contains(Search.Text?.Trim() ?? "", StringComparison.OrdinalIgnoreCase)
                || (FilterMode.SelectedIndex == 1 && !modified)
                || (FilterMode.SelectedIndex == 2 && !_warnings.Contains(key))) continue;

            var row = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 5 };
            var caption = System.Text.RegularExpressions.Regex.Replace(key.Replace(".", " · "), @"(?<=[a-z])(?=[A-Z])", " ");
            var label = new TextBlock { Text = caption, VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 };
            var inherited = values[key];
            if (modified)
            {
                var copy = _draft.Copy();
                copy.Overrides.Remove(key);
                inherited = ThemeCatalog.Resolve(copy with { Name = "Preview" })[key];
            }
            var help = key + " · inherited " + inherited;
            if (token.Kind == TokenKind.Number) help += $" · {token.Min}–{token.Max}";
            if (token.Dark.Length == 9 && token.Kind == TokenKind.Color) help += " · #AARRGGBB";
            ToolTip.SetTip(label, help);
            row.Children.Add(label);
            var reset = new Button { Content = "↶", IsEnabled = modified && !_entry!.BuiltIn, Padding = new Thickness(5, 1) };
            Avalonia.Automation.AutomationProperties.SetName(reset, "Reset " + caption);
            ToolTip.SetTip(reset, "Reset to " + inherited);
            reset.Click += (_, _) => { _draft.Overrides.Remove(key); _dirty = true; UpdatePreview(); BuildRows(); };
            Grid.SetColumn(reset, 2);
            row.Children.Add(reset);

            void Change(string value)
            {
                if (_changing || _entry!.BuiltIn || value == ResolveDraft()[key]) return;
                _draft.Overrides[key] = value;
                _dirty = reset.IsEnabled = true;
                _timer.Stop();
                _timer.Start();
            }

            Control editor;
            if (token.Kind is TokenKind.Font or TokenKind.Weight)
            {
                var choices = token.Kind == TokenKind.Weight ? new[] { "400", "500", "600", "700" }
                    : FontManager.Current.SystemFonts.Select(f => f.Name).Append("Inter").Append(values[key])
                        .Where(f => ThemeCatalog.Valid(token, f)).Distinct().Order().ToArray();
                var combo = new ComboBox { Width = 140, ItemsSource = choices, SelectedItem = values[key] };
                Avalonia.Automation.AutomationProperties.SetName(combo, caption);
                combo.SelectionChanged += (_, _) => { if (combo.SelectedItem is string value) Change(value); };
                editor = combo;
            }
            else
            {
                var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4 };
                var input = new TextBox { Width = 96, Text = values[key], FontSize = 11 };
                _inputs[key] = input;
                ColorPicker? picker = null;
                if (token.Kind == TokenKind.Color)
                {
                    var alpha = token.Dark.Length == 9;
                    picker = new ColorPicker { Color = Color.Parse(values[key]), Width = 40, IsAlphaEnabled = alpha, IsAlphaVisible = alpha };
                    Avalonia.Automation.AutomationProperties.SetName(picker, "Choose " + caption);
                    picker.ColorChanged += (_, _) =>
                    {
                        var c = picker.Color;
                        var hex = (alpha ? $"#{c.A:X2}" : "#") + $"{c.R:X2}{c.G:X2}{c.B:X2}";
                        if (input.Text != hex) input.Text = hex;
                    };
                    panel.Children.Add(picker);
                }
                Avalonia.Automation.AutomationProperties.SetName(input, caption);
                ToolTip.SetTip(input, help);
                input.TextChanged += (_, _) =>
                {
                    if (_entry?.BuiltIn != false || !_inputs.TryGetValue(key, out var active) || active != input) return;
                    var value = input.Text?.Trim() ?? "";
                    if (!ThemeCatalog.Valid(token, value))
                    {
                        _errors.Add(key);
                        Notice.Text = "Invalid value · " + help;
                        return;
                    }
                    if (_errors.Remove(key) && _errors.Count == 0) Notice.Text = "";
                    if (picker != null && picker.Color != Color.Parse(value)) picker.Color = Color.Parse(value);
                    Change(value);
                };
                input.IsReadOnly = _entry!.BuiltIn;
                if (picker != null) picker.IsEnabled = !_entry.BuiltIn;
                panel.Children.Add(input);
                editor = panel;
            }
            if (editor is ComboBox) editor.IsEnabled = !_entry!.BuiltIn;
            Grid.SetColumn(editor, 1);
            row.Children.Add(editor);
            Rows.Children.Add(row);
        }
        if (Rows.Children.Count == 0) Rows.Children.Add(new TextBlock { Text = "No matching properties." });
    }

    private void UpdatePreview()
    {
        _timer.Stop();
        var raw = ResolveDraft();
        var theme = ThemeResources.ResolveFonts(raw);
        Preview.RequestedThemeVariant = theme.Light ? ThemeVariant.Light : ThemeVariant.Dark;
        var changes = theme.Values.Keys.Where(k => _previewTheme == null || _previewTheme[k] != theme[k]).ToArray();
        ThemeResources.Populate(Preview.Resources, theme, ThemeResources.AffectsMap(changes));
        if (changes.Any(k => k.StartsWith("Hostiles.")))
            Sample.HostileColorSettings = ThemeResources.Hostiles(new() { FollowTheme = true }, theme);
        _previewTheme = theme;
        _warnings.Clear();
        var notes = new List<string>();
        void Check(string text, string surface, double min = 4.5)
        {
            var ratio = ThemeCatalog.Contrast(theme[text], theme[surface]);
            if (ratio >= min) return;
            _warnings.Add(text);
            _warnings.Add(surface);
            notes.Add($"{text} on {surface} {ratio:F1}:1");
        }
        foreach (var background in new[] { "Surface.Primary", "Surface.Selected", "Surface.Input" })
            foreach (var text in new[] { "Text.Primary", "Text.Secondary", "Text.Muted", "Text.Link" }) Check(text, background);
        foreach (var key in new[] { "Button.Primary", "Button.Hover", "Button.Pressed" }) Check("Text.OnAccent", key);
        Check("Button.DangerText", "Button.Danger");
        Check("Labels.Primary", "Map.Canvas");
        Check("Labels.Secondary", "Map.Canvas");
        Check("Focus.Ring", "Surface.Primary", 3);
        foreach (var key in raw.Values.Keys)
            if (raw[key] != theme[key]) { notes.Add(key + " unavailable · using Inter"); _warnings.Add(key); }
        foreach (var key in _draft.Overrides.Keys.Except(ThemeCatalog.Tokens.Keys)) notes.Add("Unknown property · " + key);
        Contrast.Text = notes.Count == 0 ? $"Text contrast   {ThemeCatalog.Contrast(theme["Text.Primary"], theme["Surface.Primary"]):F1}:1"
            : $"⚠ {notes.Count} warnings   ·   " + string.Join(" · ", notes.Take(2));
        ToolTip.SetTip(Contrast, string.Join(Environment.NewLine, notes));
        foreach (var (key, input) in _inputs)
            if (!_draft.Overrides.ContainsKey(key) && !_errors.Contains(key) && !input.IsFocused) input.Text = theme[key];
    }

    private async Task<bool> Confirm(string question)
    {
        var yes = new Button { Content = "Confirm", Classes = { "primary" } };
        var no = new Button { Content = "Cancel", IsCancel = true };
        var dialog = new Window { Title = "Themes", Width = 360, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, CanResize = false,
            Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children =
            {
                new TextBlock { Text = question, TextWrapping = TextWrapping.Wrap },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { no, yes } }
            }}};
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        return await dialog.ShowDialog<bool>(this);
    }

    private void Create(ThemeDefinition definition)
    {
        var name = definition.Name;
        for (int i = 2; _entries.Any(e => e.Definition.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); i++)
            name = definition.Name[..Math.Min(57, definition.Name.Length)] + " " + i;
        Select(new(Guid.NewGuid().ToString("N"), definition with { Name = name }, false));
        ThemeName.Focus();
        ThemeName.SelectAll();
    }

    private async void NewTheme(object? sender, RoutedEventArgs e)
    {
        if (!_dirty || await Confirm("Discard changes and start a new theme?"))
            Create(new(1, "New theme", _draft.BaseTheme, new()));
    }

    private void Duplicate(object? sender, RoutedEventArgs e) =>
        Create(_draft.Copy() with { Name = _draft.Name[..Math.Min(58, _draft.Name.Length)] + " copy" });

    private void Discard(object? sender, RoutedEventArgs e) =>
        Select(_entries.Contains(_entry!) ? _entry! : _entries.FirstOrDefault(t => t.Id == _service.ActiveId) ?? _entries[0]);

    private void ResetGroup(object? sender, RoutedEventArgs e)
    {
        foreach (var key in _draft.Overrides.Keys.Where(k => k.StartsWith(Group.SelectedItem + ".", StringComparison.Ordinal)).ToArray())
            _draft.Overrides.Remove(key);
        _dirty = true;
        UpdatePreview();
        BuildRows();
    }

    private async void ResetTheme(object? sender, RoutedEventArgs e)
    {
        if (!await Confirm("Reset all properties to the built-in base?")) return;
        _draft.Overrides.Clear();
        _dirty = true;
        UpdatePreview();
        BuildRows();
    }

    private async Task Persist(bool apply)
    {
        if (_errors.Count != 0) throw new InvalidDataException("Correct invalid values before saving.");
        var entry = _entry!;
        if (!entry.BuiltIn)
        {
            _draft = _draft with { Name = ThemeName.Text?.Trim() ?? "" };
            if (_entries.Any(t => t.Id != entry.Id && t.Definition.Name.Equals(_draft.Name, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Choose a unique theme name.");
            entry = entry with { Definition = _draft.Copy() };
            await _service.Repository.SaveAsync(entry);
        }
        if (apply) await _service.ActivateAsync(entry);
        _entries = await _service.Repository.ListAsync();
        Select(_entries.First(t => t.Id == entry.Id));
        Notice.Text = apply ? "Theme applied." : "Saved. Choose Apply to activate this revision.";
    }

    private async void Save(object? sender, RoutedEventArgs e) => await RunAsync(() => Persist(false));
    private async void ApplyTheme(object? sender, RoutedEventArgs e) => await RunAsync(() => Persist(true));

    private async void Delete(object? sender, RoutedEventArgs e)
    {
        if (_entry is not { BuiltIn: false } entry || !await Confirm("Delete this theme? If active, HISA Dark will be applied.")) return;
        await RunAsync(async () =>
        {
            if (_service.ActiveId == entry.Id) await _service.ActivateAsync(_entries[0]);
            _service.Repository.Delete(entry.Id);
            _entries = await _service.Repository.ListAsync();
            Select(_entries.FirstOrDefault(t => t.Id == _service.ActiveId) ?? _entries[0]);
        });
    }

    private async void Import(object? sender, RoutedEventArgs e)
    {
        if (_dirty && !await Confirm("Discard changes and import another theme?")) return;
        await RunAsync(async () =>
        {
            var files = await StorageProvider.OpenFilePickerAsync(new() { Title = "Import theme", FileTypeFilter = [ThemeFile] });
            if (files.FirstOrDefault() is not { } file) return;
            await using var stream = await file.OpenReadAsync();
            Create(await ThemeRepository.ReadAsync(stream));
            Notice.Text = "Imported for review. Save to add it to your library.";
        });
    }

    private async void Export(object? sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (_errors.Count != 0) throw new InvalidDataException("Correct invalid values before exporting.");
        var bytes = ThemeCatalog.Export(_draft);
        var file = await StorageProvider.SaveFilePickerAsync(new() { Title = "Export theme",
            SuggestedFileName = "custom.hisa-theme.json", FileTypeChoices = [ThemeFile], DefaultExtension = "json" });
        if (file == null) return;
        await using var stream = await file.OpenWriteAsync();
        stream.SetLength(0);
        await stream.WriteAsync(bytes);
        Notice.Text = "Theme exported.";
    });
}
