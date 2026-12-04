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
    private bool _showGroups;
    private string? _trailFocusKey;
    private readonly Dictionary<long, ThreatTrackerGroupRow> _groupsByKey = [];

    public ObservableCollection<ThreatTrackerRow> Rows { get; } = [];
    public ObservableCollection<ThreatTrackerGroupRow> Groups { get; } = [];
    public Func<int, string?>? ShipNameResolver { get; set; }

    public static IReadOnlyList<int> WindowOptions { get; } = [15, 30, 60, 180, 720, 1440];
    /// <summary>"Within" value meaning "systems of the open map" (whole universe in universe views).</summary>
    public const int CurrentMapJumps = -1;
    public static IReadOnlyList<int> JumpOptions { get; } = [0, CurrentMapJumps, 3, 5, 10, 15];
    public static Avalonia.Data.Converters.FuncValueConverter<int, string> JumpLabelConverter { get; } =
        new(v => v switch { CurrentMapJumps => "Map", 0 => "Any", _ => $"{v}j" });

    /// <summary>Membership test for the open map; null means every system matches (universe views).</summary>
    public Func<long, bool>? CurrentMapFilter { get; set; }

    /// <summary>Raised when a row asks to add (mode) or remove (null) a pilot from the watchlist.</summary>
    public event EventHandler<(ThreatTrackerRow Row, ThreatWatchMode? Mode)>? WatchlistRequested;
    public event EventHandler? WatchlistEditorRequested;

    internal void RequestWatchlist(ThreatTrackerRow row, ThreatWatchMode? mode) => WatchlistRequested?.Invoke(this, (row, mode));
    public void OpenWatchlistEditor() => WatchlistEditorRequested?.Invoke(this, EventArgs.Empty);

    private bool PassesDistance(long systemId, int? jumps) => _maxJumps switch
    {
        0 => true,
        CurrentMapJumps => CurrentMapFilter is null || CurrentMapFilter(systemId),
        _ => jumps is not null && jumps <= _maxJumps
    };
    public static IReadOnlyList<int> ScoreOptions { get; } = [0, 25, 50, 75];

    public event PropertyChangedEventHandler? PropertyChanged;
    public event EventHandler? PreferencesChanged;
    public event EventHandler<long>? SystemNavigationRequested;
    /// <summary>Raised when the pilot or group whose trail is drawn on the map changes.</summary>
    public event EventHandler? TrailFocusChanged;
    /// <summary>Raised when a group row opens, so the owner can load long-term movement lazily.</summary>
    public event EventHandler<ThreatTrackerGroupRow>? GroupExpanded;

    /// <summary>Pilots tab (false) or Groups tab (true).</summary>
    public bool ShowGroups
    {
        get => _showGroups;
        set
        {
            if (!Set(ref _showGroups, value)) return;
            OnPropertyChanged(nameof(ShowPilots));
            OnPropertyChanged(nameof(IsEmpty));
            OnPropertyChanged(nameof(EmptyText));
            OnPropertyChanged(nameof(Summary));
            PreferencesChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public bool ShowPilots
    {
        get => !_showGroups;
        set => ShowGroups = !value;
    }

    /// <summary>"p:&lt;name&gt;" for a pilot, "g:&lt;key&gt;" for a group, or null when no trail is shown.</summary>
    public string? TrailFocusKey
    {
        get => _trailFocusKey;
        set
        {
            if (!Set(ref _trailFocusKey, value)) return;
            foreach (var row in Rows) row.NotifyTrailChanged();
            foreach (var group in Groups) group.NotifyTrailChanged();
            TrailFocusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void ToggleTrail(string key) => TrailFocusKey = _trailFocusKey == key ? null : key;
    internal void OnGroupExpanded(ThreatTrackerGroupRow row) => GroupExpanded?.Invoke(this, row);
    internal void RequestNavigate(long systemId) => SystemNavigationRequested?.Invoke(this, systemId);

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
        set { if (Set(ref _maxJumps, Math.Max(CurrentMapJumps, value))) { Reapply(); PreferencesChanged?.Invoke(this, EventArgs.Empty); } }
    }

    public bool AlwaysOnTop
    {
        get => _alwaysOnTop;
        set { if (Set(ref _alwaysOnTop, value)) PreferencesChanged?.Invoke(this, EventArgs.Empty); }
    }

    public string EmptyText
    {
        get => _showGroups
            ? "No groups yet. Pilots become a group once they are reported together or share a killmail."
            : _emptyText;
        private set => Set(ref _emptyText, value);
    }

    public bool IsEmpty => _showGroups ? Groups.Count == 0 : Rows.Count == 0;

    public string Summary => _showGroups
        ? Groups.Count == 0 ? "No groups" : $"{Groups.Count} group{(Groups.Count == 1 ? "" : "s")} · largest ~{Groups.Max(g => g.EstimatedSize)}"
        : Rows.Count == 0
            ? "No active hostiles"
            : $"{Rows.Count} hostile{(Rows.Count == 1 ? "" : "s")} · top {Rows.Max(r => r.Score)}";

    /// <summary>Replaces the group list; keeps row objects (and expansion state) stable by group key.</summary>
    public void UpdateGroups(IReadOnlyList<HostileGroupView> groups, IReadOnlyDictionary<long, int> jumpsBySystemId, DateTime nowUtc)
    {
        var visible = new List<ThreatTrackerGroupRow>();
        foreach (var group in groups)
        {
            int? jumps = jumpsBySystemId.TryGetValue(group.LastSighting.SystemId, out var j) ? j : null;
            if (!PassesDistance(group.LastSighting.SystemId, jumps)) continue;
            if (group.MaxScore < _minimumScore) continue;
            if (!_groupsByKey.TryGetValue(group.Key, out var row))
            {
                _groupsByKey[group.Key] = row = new ThreatTrackerGroupRow(this, group.Key);
            }

            row.Update(group, jumps, nowUtc);
            visible.Add(row);
        }

        // Newest sighting first; ties (same minute) by threat.
        visible = visible
            .OrderByDescending(r => TruncateToMinute(r.Group!.LastSighting.TimestampUtc))
            .ThenByDescending(r => r.Score)
            .ToList();

        for (var i = Groups.Count - 1; i >= 0; i--)
        {
            if (!visible.Contains(Groups[i])) Groups.RemoveAt(i);
        }

        for (var i = 0; i < visible.Count; i++)
        {
            var current = Groups.IndexOf(visible[i]);
            if (current < 0) Groups.Insert(i, visible[i]);
            else if (current != i) Groups.Move(current, i);
        }

        foreach (var stale in _groupsByKey.Keys.Where(k => groups.All(g => g.Key != k)).ToList())
        {
            _groupsByKey.Remove(stale);
        }

        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
    }

    public void LoadPreferences(ThreatTrackerPreferences preferences)
    {
        _minimumScore = Math.Clamp(preferences.MinimumScore, 0, 100);
        _windowMinutes = Math.Clamp(preferences.WindowMinutes, 5, 1440);
        _maxJumps = Math.Clamp(preferences.MaxJumps, CurrentMapJumps, 50);
        _alwaysOnTop = preferences.AlwaysOnTop;
        _showGroups = preferences.ShowGroups;
        OnPropertyChanged(nameof(ShowGroups));
        OnPropertyChanged(nameof(ShowPilots));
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
        AlwaysOnTop = _alwaysOnTop,
        ShowGroups = _showGroups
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
        foreach (var group in Groups) group.RefreshAge(nowUtc);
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
            if (!PassesDistance(hostile.LastSighting.SystemId, jumps)) continue;

            if (!_rowsByName.TryGetValue(hostile.Name, out var row))
            {
                _rowsByName[hostile.Name] = row = new ThreatTrackerRow(this, hostile.Name);
            }

            row.Update(hostile, jumps, nowUtc);
            visible.Add(row);
        }

        // Newest sighting first; ties (same minute) by threat.
        visible = visible
            .OrderByDescending(r => TruncateToMinute(r.LastSeenUtc))
            .ThenByDescending(r => r.Score)
            .ToList();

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

    private static DateTime TruncateToMinute(DateTime t) => new(t.Ticks - t.Ticks % TimeSpan.TicksPerMinute, t.Kind);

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
    public bool ShowGroups { get; set; }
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
    public DateTime LastSeenUtc => _hostile?.LastSighting.TimestampUtc ?? DateTime.MinValue;
    public ThreatWatchEntry? Watch => _hostile?.Watch;
    public bool IsWatchlisted => _hostile?.Watch is not null;
    public string WatchText => _hostile?.Watch is { } w ? (w.Label.Length > 0 ? $"★ {w.Label}" : "★") : string.Empty;
    public string JumpTooltip => $"Show {LastSystemName} on the map";
    public string CynoText => _hostile?.CynoSuspect is { } s
        ? $"{(s.Strength == CynoSuspicionStrength.Strong ? "Likely" : "Possible")} cyno for {s.LinkedTo}: {string.Join("; ", s.Evidence)}"
        : string.Empty;
    public bool HasCynoSuspect => _hostile?.CynoSuspect is not null;
    public void AddToWatchlist() => _owner.RequestWatchlist(this, ThreatWatchMode.Priority);
    public void IgnoreName() => _owner.RequestWatchlist(this, ThreatWatchMode.Ignore);
    public void RemoveFromWatchlist() => _owner.RequestWatchlist(this, null);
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
    public string MovementText => _hostile?.Movement?.Describe() ?? string.Empty;
    public bool HasMovement => _hostile?.Movement is { Legs.Count: > 0 };
    public string TrailKey => $"p:{Name}";
    public bool IsTrailShown => _owner.TrailFocusKey == TrailKey;
    public string TrailButtonText => IsTrailShown ? "Hide trail" : "Show trail";
    public bool IsInGroup => _hostile?.GroupKey is not null;

    private string _stagingText = string.Empty;

    /// <summary>Systems seen on several days over the retention window; loaded when the row opens.</summary>
    public string StagingText
    {
        get => _stagingText;
        set { if (_stagingText != value) { _stagingText = value; Changed(); Changed(nameof(HasStaging)); } }
    }

    public bool HasStaging => !string.IsNullOrEmpty(_stagingText);

    public void ToggleTrail() => _owner.ToggleTrail(TrailKey);

    internal void NotifyTrailChanged()
    {
        Changed(nameof(IsTrailShown));
        Changed(nameof(TrailButtonText));
    }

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
        var tags = Profile is null
            ? new List<ThreatTrackerTag>()
            : ThreatClassifier.Ordered(Profile.Archetypes).Take(4)
                .Select(a => new ThreatTrackerTag { Text = ThreatClassifier.Describe(a), Background = TagBrush(a) })
                .ToList();
        if (hostile.CynoSuspect is { } suspect)
        {
            tags.Insert(0, new ThreatTrackerTag { Text = $"Cyno for {suspect.LinkedTo}?", Background = DangerTagBrush });
        }

        Tags = tags;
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

    internal static IBrush TagBrushFor(ThreatArchetype archetype) => TagBrush(archetype);
    internal static string FormatAge(TimeSpan age) => ReportAge(age);

    private static IBrush TagBrush(ThreatArchetype archetype) => archetype switch
    {
        ThreatArchetype.HotDropper or ThreatArchetype.BlackOps or ThreatArchetype.Capital or ThreatArchetype.CynoAlt
            or ThreatArchetype.Hunter or ThreatArchetype.MiningHunter => DangerTagBrush,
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

/// <summary>An inferred group of hostiles flying together.</summary>
public sealed class ThreatTrackerGroupRow : INotifyPropertyChanged
{
    private readonly ThreatTrackerViewModel _owner;
    private HostileGroupView? _group;
    private bool _isExpanded;
    private string _age = string.Empty;
    private string _membership = string.Empty;
    private string _stagingText = string.Empty;

    public ThreatTrackerGroupRow(ThreatTrackerViewModel owner, long key)
    {
        _owner = owner;
        Key = key;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public long Key { get; }
    public HostileGroupView? Group => _group;
    public string Name => _group?.Name ?? string.Empty;
    public int EstimatedSize => _group?.EstimatedSize ?? 0;
    public int Score => _group?.MaxScore ?? 0;
    public string ScoreText => _group is null || _group.Level == ThreatLevel.Unknown ? "…" : Score.ToString(CultureInfo.InvariantCulture);
    public IBrush ScoreBrush => new ImmutableSolidColorBrush(ThreatTrackerRow.ToAvalonia(_group?.Level ?? ThreatLevel.Unknown));
    public string SizeText => _group is null ? string.Empty
        : $"~{_group.EstimatedSize} pilots · {_group.ActiveMembers.Count} tracked · cohesion {_group.Cohesion:0.#}";
    public long LastSystemId => _group?.LastSighting.SystemId ?? 0;
    public string LastSystemName => _group?.LastSighting.SystemName ?? string.Empty;
    public int? Jumps { get; private set; }
    public string JumpsText => Jumps is { } j ? $"{j}j" : string.Empty;
    public string DoctrineText { get; private set; } = string.Empty;
    public string MembersText { get; private set; } = string.Empty;
    public string MovementText => _group?.Movement.Describe() ?? string.Empty;
    public IReadOnlyList<ThreatTrackerTag> Tags { get; private set; } = [];
    public IReadOnlyList<ThreatTrackerSighting> Sightings { get; private set; } = [];
    public string TrailKey => $"g:{Key}";
    public string JumpTooltip => $"Show {LastSystemName} on the map";
    public bool IsTrailShown => _owner.TrailFocusKey == TrailKey;
    public string TrailButtonText => IsTrailShown ? "Hide trail" : "Show trail";

    public string Age
    {
        get => _age;
        private set { if (_age != value) { _age = value; Changed(); } }
    }

    /// <summary>Dominant corp/alliance tickers, resolved by the owner.</summary>
    public string Membership
    {
        get => _membership;
        set { if (_membership != value) { _membership = value; Changed(); } }
    }

    public string StagingText
    {
        get => _stagingText;
        set { if (_stagingText != value) { _stagingText = value; Changed(); Changed(nameof(HasStaging)); } }
    }

    public bool HasStaging => !string.IsNullOrEmpty(_stagingText);

    public bool IsExpanded
    {
        get => _isExpanded;
        set
        {
            if (_isExpanded == value) return;
            _isExpanded = value;
            Changed();
            if (value) _owner.OnGroupExpanded(this);
        }
    }

    public void ToggleTrail() => _owner.ToggleTrail(TrailKey);
    public void NavigateToSystem() => _owner.RequestNavigate(LastSystemId);

    internal void NotifyTrailChanged()
    {
        Changed(nameof(IsTrailShown));
        Changed(nameof(TrailButtonText));
    }

    internal void Update(HostileGroupView group, int? jumps, DateTime nowUtc)
    {
        _group = group;
        Jumps = jumps;
        DoctrineText = group.Doctrine.Count == 0 ? "—"
            : string.Join(", ", group.Doctrine.Select(d => $"{_owner.ShipNameResolver?.Invoke(d.ShipTypeId) ?? $"#{d.ShipTypeId}"} ×{d.Count}"));
        var tracked = group.ActiveMembers.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        MembersText = string.Join(", ", group.ActiveMembers.Take(12).Select(m => m.Profile is { } p ? $"{m.Name} ({p.Score})" : m.Name)
            .Concat(group.AllMembers.Where(m => !tracked.Contains(m.Name)).Take(6).Select(m => m.Name)));
        Tags = ThreatClassifier.Ordered(group.Archetypes).Take(4)
            .Select(a => new ThreatTrackerTag { Text = ThreatClassifier.Describe(a), Background = ThreatTrackerRow.TagBrushFor(a) })
            .ToList();
        Sightings = group.Trail.AsEnumerable().Reverse().Take(8).Select(s => new ThreatTrackerSighting
        {
            Age = ThreatTrackerRow.FormatAge(nowUtc - s.TimestampUtc),
            SystemName = s.SystemName,
            Detail = s.Source == HostileSightingSource.Killmail
                ? $"killmail, {s.ReportedCount} involved"
                : s.ReportedCount > 1 ? $"intel, {s.ReportedCount} reported" : "intel"
        }).ToList();
        Age = ThreatTrackerRow.FormatAge(nowUtc - group.LastSighting.TimestampUtc);
        Changed(string.Empty);
    }

    internal void RefreshAge(DateTime nowUtc)
    {
        if (_group is not null) Age = ThreatTrackerRow.FormatAge(nowUtc - _group.LastSighting.TimestampUtc);
    }

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
