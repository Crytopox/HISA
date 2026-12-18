using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Hisa.Core.Models;

namespace Hisa.App;

/// <summary>Edits the hand-made threat watchlist. Changes apply when saved.</summary>
public partial class ThreatWatchlistWindow : Window
{
    private readonly MainWindowViewModel? _main;
    private readonly ThreatWatchlistEditor _editor = new();

    public ThreatWatchlistWindow()
    {
        InitializeComponent();
        DataContext = _editor;
    }

    public ThreatWatchlistWindow(MainWindowViewModel main) : this()
    {
        _main = main;
        _editor.Load(main.GetWatchlistSnapshot());
    }

    private void OnAddClicked(object? sender, RoutedEventArgs e)
    {
        _editor.AddNew();
        NewNameBox.Focus();
    }

    private void OnNewNameKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        _editor.AddNew();
        e.Handled = true;
    }

    private void OnRemoveClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatWatchlistEditorRow row) _editor.Remove(row);
    }

    private void OnCancelClicked(object? sender, RoutedEventArgs e) => Close();

    private async void OnSaveClicked(object? sender, RoutedEventArgs e)
    {
        _editor.AddNew();
        if (_main is not null) await _main.SaveWatchlistAsync(_editor.ToEntries());
        Close();
    }
}

public sealed class ThreatWatchlistEditor : INotifyPropertyChanged
{
    private string _newName = string.Empty;
    private string _newLabel = string.Empty;
    private ThreatWatchMode _newMode = ThreatWatchMode.Priority;
    private ThreatWatchKind _newKind = ThreatWatchKind.Pilot;

    public static IReadOnlyList<ThreatWatchMode> Modes { get; } = [ThreatWatchMode.Priority, ThreatWatchMode.Ignore];
    public static IReadOnlyList<ThreatWatchKind> Kinds { get; } = [ThreatWatchKind.Pilot, ThreatWatchKind.Corporation];

    public ObservableCollection<ThreatWatchlistEditorRow> Entries { get; } = [];
    public bool IsEmpty => Entries.Count == 0;

    public string NewName { get => _newName; set => Set(ref _newName, value); }
    public string NewLabel { get => _newLabel; set => Set(ref _newLabel, value); }
    public ThreatWatchMode NewMode { get => _newMode; set => Set(ref _newMode, value); }
    public ThreatWatchKind NewKind
    {
        get => _newKind;
        set { if (!EqualityComparer<ThreatWatchKind>.Default.Equals(_newKind, value)) { _newKind = value; OnChanged(nameof(NewKind)); OnChanged(nameof(NewNameWatermark)); } }
    }

    public string NewNameWatermark => NewKind == ThreatWatchKind.Corporation ? "Corporation name or ticker" : "Character name";

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Load(IEnumerable<ThreatWatchEntry> entries)
    {
        Entries.Clear();
        foreach (var e in entries.OrderBy(e => e.Kind).ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
        {
            Entries.Add(new ThreatWatchlistEditorRow
            {
                Name = e.Name, Kind = e.Kind, CharacterId = e.CharacterId, CorporationId = e.CorporationId, Ticker = e.Ticker,
                Label = e.Label, Note = e.Note, Mode = e.Mode
            });
        }

        OnChanged(nameof(IsEmpty));
    }

    /// <summary>Adds the pending name (if any); an existing entry with the same name is updated instead.</summary>
    public void AddNew()
    {
        var name = NewName.Trim();
        if (name.Length == 0) return;
        var existing = Entries.FirstOrDefault(e => e.Kind == NewKind && string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            existing.Mode = NewMode;
            if (NewLabel.Trim().Length > 0) existing.Label = NewLabel.Trim();
        }
        else
        {
            var row = new ThreatWatchlistEditorRow { Name = name, Kind = NewKind, Label = NewLabel.Trim(), Mode = NewMode };
            var index = 0;
            while (index < Entries.Count && (Entries[index].Kind < NewKind
                   || (Entries[index].Kind == NewKind && string.Compare(Entries[index].Name, name, StringComparison.OrdinalIgnoreCase) < 0))) index++;
            Entries.Insert(index, row);
        }

        NewName = string.Empty;
        NewLabel = string.Empty;
        OnChanged(nameof(IsEmpty));
    }

    public void Remove(ThreatWatchlistEditorRow row)
    {
        Entries.Remove(row);
        OnChanged(nameof(IsEmpty));
    }

    public List<ThreatWatchEntry> ToEntries() => Entries.Select(r => new ThreatWatchEntry
    {
        Name = r.Name, Kind = r.Kind, CharacterId = r.CharacterId, CorporationId = r.CorporationId, Ticker = r.Ticker, Label = r.Label?.Trim() ?? string.Empty, Note = r.Note?.Trim() ?? string.Empty, Mode = r.Mode
    }).ToList();

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        OnChanged(name);
    }

    private void OnChanged(string? name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ThreatWatchlistEditorRow : INotifyPropertyChanged
{
    private string _label = string.Empty;
    private string _note = string.Empty;
    private ThreatWatchMode _mode;

    public required string Name { get; init; }
    public ThreatWatchKind Kind { get; init; }
    public long? CharacterId { get; init; }
    public long? CorporationId { get; init; }
    public string? Ticker { get; init; }
    public string KindText => Kind == ThreatWatchKind.Corporation ? "CORP" : "PILOT";
    public string IdText => Kind switch
    {
        ThreatWatchKind.Corporation when CorporationId is { } corp => Ticker is { Length: > 0 } t ? $"[{t}] · id {corp}" : $"id {corp}",
        ThreatWatchKind.Corporation when Ticker is { Length: > 0 } t => $"ticker [{t}] · matched when a member is seen",
        ThreatWatchKind.Corporation => "name or ticker, resolving…",
        _ => CharacterId is { } id ? $"id {id}" : "id not resolved yet"
    };
    public string Label { get => _label; set { _label = value; Changed(); } }
    public string Note { get => _note; set { _note = value; Changed(); } }
    public ThreatWatchMode Mode { get => _mode; set { _mode = value; Changed(); } }

    public event PropertyChangedEventHandler? PropertyChanged;
    private void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
