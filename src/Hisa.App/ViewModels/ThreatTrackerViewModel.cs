using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Media.Immutable;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.App;

public enum ThreatTrackerMode
{
    Docked = 0,
    Floating = 1,
    Hidden = 2
}

/// <summary>State for the Threat Tracker panel. Lives on the UI thread; shared by the docked panel and its pop-out window.</summary>
public sealed class ThreatTrackerViewModel : INotifyPropertyChanged
{
    private readonly Dictionary<string, ThreatTrackerRow> _rowsByName = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<TrackedHostile> _last = [];
    private IReadOnlyDictionary<long, int> _jumpsBySystemId = new Dictionary<long, int>();
    private int _minimumScore;
    private int _windowMinutes = 60;
    private int _maxJumps;
    private bool _alwaysOnTop = true;
    private string _emptyText = "No hostiles reported yet.";

    public ObservableCollection<ThreatTrackerRow> Rows { get; } = [];
    public Func<int, string?>? ShipNameResolver { get; set; }

    public static IReadOnlyList<int> WindowOptions { get; } = [15, 30, 60, 180, 720, 1440];
    public static IReadOnlyList<int> JumpOptions { get; } = [0, 3, 5, 10, 15];
    public static IReadOnlyList<int> ScoreOptions { get; } = [0, 25, 50, 75];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? PreferencesChanged;
    public event EventHandler<long>? SystemNavigationRequested;

    public int MinimumScore
    {
        get => _minimumScore;
        set { if (Set(ref _minimumScore, value)) { Reapply(); PreferencesChanged?.Invoke(this, EventArgs.Empty); } }
    }

    public int WindowMinutes
    {
        get => _windowMinutes;
        set { if (Set(ref _windowMinutes, Math.Max(5, value))) PreferencesChanged?.Invoke(this, EventArgs.Empty); }
    }

    /// <summary>0 means any distance.</summary>
    public int MaxJumps
    {
        get => _maxJumps;
        set { if (Set(ref _maxJumps, Math.Max(0, value))) { Reapply(); PreferencesChanged?.Invoke(this, EventArgs.Empty); } }
    }

    public bool AlwaysOnTop
    {
        get => _alwaysOnTop;
        set { if (Set(ref _alwaysOnTop, value)) PreferencesChanged?.Invoke(this, EventArgs.Empty); }
    }

    public string EmptyText
    {
        get => _emptyText;
        private set => Set(ref _emptyText, value);
    }

    public bool IsEmpty => Rows.Count == 0;

    public string Summary => Rows.Count == 0
        ? "No active hostiles"
        : $"{Rows.Count} hostile{(Rows.Count == 1 ? "" : "s")} · top {Rows.Max(r => r.Score)}";

    public void LoadPreferences(ThreatTrackerPreferences preferences)
    {
        _minimumScore = Math.Clamp(preferences.MinimumScore, 0, 100);
        _windowMinutes = Math.Clamp(preferences.WindowMinutes, 5, 1440);
        _maxJumps = Math.Clamp(preferences.MaxJumps, 0, 50);
        _alwaysOnTop = preferences.AlwaysOnTop;
        OnPropertyChanged(nameof(MinimumScore));
        OnPropertyChanged(nameof(WindowMinutes));
        OnPropertyChanged(nameof(MaxJumps));
        OnPropertyChanged(nameof(AlwaysOnTop));
    }

    public ThreatTrackerPreferences GetPreferences() => new()
    {
        MinimumScore = _minimumScore,
        WindowMinutes = _windowMinutes,
        MaxJumps = _maxJumps,
        AlwaysOnTop = _alwaysOnTop
    };

    /// <summary>Replaces the list with the tracker's current view; keeps row objects (and expansion state) stable.</summary>
    public void Update(IReadOnlyList<TrackedHostile> hostiles, IReadOnlyDictionary<long, int> jumpsBySystemId, DateTime nowUtc)
    {
        _last = hostiles;
        _jumpsBySystemId = jumpsBySystemId;
        Apply(nowUtc);
    }

    public void RefreshAges(DateTime nowUtc)
    {
        foreach (var row in Rows) row.RefreshAge(nowUtc);
    }

    internal void RequestNavigate(ThreatTrackerRow row) => SystemNavigationRequested?.Invoke(this, row.LastSystemId);

    /// <summary>Raised when a row opens, so the owner can load companions lazily.</summary>
    public event EventHandler<ThreatTrackerRow>? RowExpanded;

    internal void OnRowExpanded(ThreatTrackerRow row) => RowExpanded?.Invoke(this, row);

    private void Reapply() => Apply(DateTime.UtcNow);

    private void Apply(DateTime nowUtc)
    {
        var visible = new List<ThreatTrackerRow>();
        foreach (var hostile in _last)
        {
            int? jumps = _jumpsBySystemId.TryGetValue(hostile.LastSighting.SystemId, out var j) ? j : null;
            var score = hostile.Profile?.Score ?? 0;
            if (score < _minimumScore) continue;
            if (_maxJumps > 0 && (jumps is null || jumps > _maxJumps)) continue;

            if (!_rowsByName.TryGetValue(hostile.Name, out var row))
            {
                _rowsByName[hostile.Name] = row = new ThreatTrackerRow(this, hostile.Name);
            }

            row.Update(hostile, jumps, nowUtc);
            visible.Add(row);
        }

        // Sync the observable collection in place to avoid resetting scroll/expansion.
        for (var i = Rows.Count - 1; i >= 0; i--)
        {
            if (!visible.Contains(Rows[i])) Rows.RemoveAt(i);
        }

        for (var i = 0; i < visible.Count; i++)
        {
            var current = Rows.IndexOf(visible[i]);
            if (current < 0) Rows.Insert(i, visible[i]);
            else if (current != i) Rows.Move(current, i);
        }

        foreach (var stale in _rowsByName.Keys.Where(k => _last.All(h => !string.Equals(h.Name, k, StringComparison.OrdinalIgnoreCase))).ToList())
        {
            _rowsByName.Remove(stale);
        }

        EmptyText = _last.Count == 0 ? "No hostiles reported yet." : "No hostiles match the filters.";
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

public sealed class ThreatTrackerPreferences
{
    public int MinimumScore { get; set; }
    public int WindowMinutes { get; set; } = 60;
    public int MaxJumps { get; set; }
    public bool AlwaysOnTop { get; set; } = true;
}

public sealed class ThreatTrackerTag
{
    public required string Text { get; init; }
    public required IBrush Background { get; init; }
}

public sealed class ThreatTrackerSighting
{
    public required string Age { get; init; }
    public required string SystemName { get; init; }
    public required string Detail { get; init; }
}

public sealed class ThreatTrackerRow : INotifyPropertyChanged
{
    // Immutable brushes carry no thread affinity, so rows can be built off the UI thread (and in tests).
    private static readonly IBrush DangerTagBrush = new ImmutableSolidColorBrush(Color.Parse("#5A2430"));
    private static readonly IBrush GangTagBrush = new ImmutableSolidColorBrush(Color.Parse("#2A3B5C"));
    private static readonly IBrush MildTagBrush = new ImmutableSolidColorBrush(Color.Parse("#2B3A33"));
    private static readonly IBrush NeutralTagBrush = new ImmutableSolidColorBrush(Color.Parse("#2E3440"));

    private readonly ThreatTrackerViewModel _owner;
    private TrackedHostile? _hostile;
    private bool _isExpanded;
    private Bitmap? _portrait;
    private string _age = string.Empty;
    private string _membership = string.Empty;
    private IReadOnlyList<HostileCompanion> _companions = [];

    public ThreatTrackerRow(ThreatTrackerViewModel owner, string name)
    {
        _owner = owner;
        Name = name;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string Name { get; }
    public long? CharacterId => _hostile?.CharacterId;
    public PilotThreatProfile? Profile => _hostile?.Profile;
    public int Score => Profile?.Score ?? 0;
    public string ScoreText => Profile is null ? "…" : Score.ToString(CultureInfo.InvariantCulture);
    public IBrush ScoreBrush => new ImmutableSolidColorBrush(ToAvalonia(Profile is null ? ThreatLevel.Unknown : Profile.Level));
    public string LevelText => Profile is null ? (CharacterId is null ? "Unconfirmed" : "Profiling…") : Profile.Level.ToString();
    public string ConfidenceText => Profile is null ? string.Empty
        : $"{(Profile.DeepAnalysisComplete ? "Deep" : "Quick")} · {Profile.Confidence:P0} confidence";
    public long LastSystemId => _hostile?.LastSighting.SystemId ?? 0;
    public string LastSystemName => _hostile?.LastSighting.SystemName ?? string.Empty;
    public int? Jumps { get; private set; }
    public string JumpsText => Jumps is { } j ? $"{j}j" : string.Empty;
    public string ShipText { get; private set; } = string.Empty;
    public string GroupText { get; private set; } = string.Empty;
    public IReadOnlyList<ThreatTrackerTag> Tags { get; private set; } = [];
    public IReadOnlyList<string> Reasons => Profile?.Reasons ?? [];
    public IReadOnlyList<string> Signals => Profile?.Signals ?? [];
    public string TopShipsText => Profile is null || Profile.TopShips.Count == 0 ? "—"
        : string.Join(", ", Profile.TopShips.Take(5).Select(s => $"{s.Name} ({s.Kills})"));
    public string TopSystemsText => Profile is null || Profile.TopSystems.Count == 0 ? "—"
        : string.Join(", ", Profile.TopSystems.Take(4).Select(s => s.Name));
    public string StatsText => Profile is null ? string.Empty
        : $"{Profile.ShipsDestroyed:N0} kills · {Profile.ShipsLost:N0} losses · {Profile.KillsLast7Days} kills/7d · danger {Profile.DangerRatio}%";
    public string GangText => Profile?.MedianGangSize is { } g
        ? $"Typical gang ~{g:0}{(Profile.SoloRatio is { } s ? $" · solo {s:P0}" : string.Empty)}"
        : string.Empty;
    public string AgeText => Profile?.BirthdayUtc is { } b ? $"Character age {(int)(DateTime.UtcNow - b).TotalDays:N0} days" : string.Empty;
    public IReadOnlyList<double> ActivityBars { get; private set; } = [];
    public IReadOnlyList<ThreatTrackerSighting> Sightings { get; private set; } = [];

    public IReadOnlyList<HostileCompanion> Companions
    {
        get => _companions;
        set { _companions = value; Changed(); Changed(nameof(CompanionsText)); }
    }

    public string CompanionsText => _companions.Count == 0 ? "None seen yet"
        : string.Join(", ", _companions.Take(8).Select(c => $"{c.Name} ×{c.TimesSeenTogether}"));

    public string Age
    {
        get => _age;
        private set { if (_age != value) { _age = value; Changed(); } }
    }

    public string Membership
    {
        get => _membership;
        set { if (_membership != value) { _membership = value; Changed(); } }
    }

    public Bitmap? Portrait
    {
        get => _portrait;
        set { if (!ReferenceEquals(_portrait, value)) { _portrait = value; Changed(); } }
    }

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            Changed();
            if (value) _owner.OnRowExpanded(this);
        }
    }

    public void NavigateToSystem() => _owner.RequestNavigate(this);

    internal void Update(TrackedHostile hostile, int? jumps, DateTime nowUtc)
    {
        _hostile = hostile;
        Jumps = jumps;
        var last = hostile.LastSighting;
        ShipText = last.ShipTypeId is { } ship ? _owner.ShipNameResolver?.Invoke(ship) ?? string.Empty : string.Empty;
        var maxCount = hostile.RecentSightings.Where(s => nowUtc - s.TimestampUtc < TimeSpan.FromHours(2))
            .Select(s => s.ReportedCount).DefaultIfEmpty(1).Max();
        GroupText = maxCount > 1 ? $"+{maxCount - 1} with them" : string.Empty;
        Tags = Profile is null
            ? []
            : ThreatClassifier.Ordered(Profile.Archetypes).Take(4)
                .Select(a => new ThreatTrackerTag { Text = ThreatClassifier.Describe(a), Background = TagBrush(a) })
                .ToList();
        var hours = Profile?.ActivityByHour;
        var peak = hours is { Count: 24 } ? Math.Max(1, hours.Max()) : 1;
        ActivityBars = hours is { Count: 24 } ? hours.Select(h => 2 + 22.0 * h / peak).ToList() : [];
        Sightings = hostile.RecentSightings.Take(8).Select(s => new ThreatTrackerSighting
        {
            Age = ReportAge(nowUtc - s.TimestampUtc),
            SystemName = s.SystemName,
            Detail = s.Source == HostileSightingSource.Killmail
                ? (s.IsVictim ? "died (killmail)" : $"on killmail, {s.ReportedCount} involved")
                : (s.ReportedCount > 1 ? $"intel, {s.ReportedCount} reported" : "intel")
        }).ToList();
        Age = ReportAge(nowUtc - last.TimestampUtc);
        Changed(string.Empty);
    }

    internal void RefreshAge(DateTime nowUtc)
    {
        if (_hostile is not null) Age = ReportAge(nowUtc - _hostile.LastSighting.TimestampUtc);
    }

    internal static Color ToAvalonia(ThreatLevel level) => level switch
    {
        ThreatLevel.Critical => Color.Parse("#E0245E"),
        ThreatLevel.High => Color.Parse("#F2622E"),
        ThreatLevel.Medium => Color.Parse("#E8C547"),
        ThreatLevel.Low => Color.Parse("#5FB88A"),
        _ => Color.Parse("#566175")
    };

    private static IBrush TagBrush(ThreatArchetype archetype) => archetype switch
    {
        ThreatArchetype.HotDropper or ThreatArchetype.BlackOps or ThreatArchetype.Capital or ThreatArchetype.CynoAlt
            or ThreatArchetype.Hunter => DangerTagBrush,
        ThreatArchetype.Solo or ThreatArchetype.SmallGang or ThreatArchetype.NanoGang or ThreatArchetype.MediumGang
            or ThreatArchetype.LargeFleet or ThreatArchetype.Ganker => GangTagBrush,
        ThreatArchetype.Explorer or ThreatArchetype.Pve => MildTagBrush,
        _ => NeutralTagBrush
    };

    private static string ReportAge(TimeSpan age) => age.TotalMinutes < 1 ? "now"
        : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m"
        : age.TotalDays < 1 ? $"{(int)age.TotalHours}h"
        : $"{(int)age.TotalDays}d";

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
