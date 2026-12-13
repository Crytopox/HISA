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
    private readonly Dictionary<string, ThreatTrackerGroupRow> _groupsByKey = new(StringComparer.OrdinalIgnoreCase);

    public ObservableCollection<ThreatTrackerRow> Rows { get; } = [];
    public ObservableCollection<ThreatTrackerGroupRow> Groups { get; } = [];
    public Func<int, string?>? ShipNameResolver { get; set; }

    public static IReadOnlyList<int> WindowOptions { get; } = [5, 10, 15, 30, 60, 180, 720, 1440];
    /// <summary>"45m" under an hour, "3h" from an hour up.</summary>
    public static string FormatWindow(int minutes) =>
        minutes < 60 ? $"{minutes}m" : minutes % 60 == 0 ? $"{minutes / 60}h" : $"{minutes / 60.0:0.#}h";
    public static Avalonia.Data.Converters.FuncValueConverter<int, string> WindowLabelConverter { get; } = new(FormatWindow);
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

    public string PilotsTabText => Rows.Count == 0 ? "Pilots" : $"Pilots {Rows.Count}";
    public string GroupsTabText => Groups.Count == 0 ? "Fleets" : $"Fleets {Groups.Count}";

    /// <summary>Raised when a member chip asks to show a pilot, so the panel can scroll it into view.</summary>
    public event EventHandler<ThreatTrackerRow>? RowFocusRequested;

    /// <summary>Switches to the Pilots tab and opens that pilot's row.</summary>
    public void FocusPilot(string name)
    {
        var row = Rows.FirstOrDefault(r => string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase));
        if (row is null) return;
        ShowPilots = true;
        row.IsExpanded = true;
        RowFocusRequested?.Invoke(this, row);
    }

    /// <summary>Recency bucket used for the thin section headers in the time-sorted lists.</summary>
    internal static string RecencySection(TimeSpan age) =>
        age < TimeSpan.FromMinutes(10) ? "NOW" : age < TimeSpan.FromHours(1) ? "LAST HOUR" : "EARLIER";

    private static void AssignSections<T>(IReadOnlyList<T> ordered, Func<T, DateTime> lastSeen, Action<T, string> set, DateTime nowUtc)
    {
        string? previous = null;
        foreach (var item in ordered)
        {
            var section = RecencySection(nowUtc - lastSeen(item));
            set(item, section == previous ? string.Empty : section);
            previous = section;
        }
    }

    private void NotifyCounts()
    {
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
        OnPropertyChanged(nameof(PilotsTabText));
        OnPropertyChanged(nameof(GroupsTabText));
    }

    public string Summary => _showGroups
        ? Groups.Count == 0 ? "No hostiles" : UnitSummary()
        : Rows.Count == 0
            ? "No active hostiles"
            : $"{Rows.Count} hostile{(Rows.Count == 1 ? "" : "s")} · top {Rows.Max(r => r.Score)}";

    private string UnitSummary()
    {
        var groups = Groups.Count(g => !g.IsSolo);
        var solo = Groups.Count - groups;
        var parts = new List<string>();
        if (groups > 0) parts.Add($"{groups} group{(groups == 1 ? "" : "s")} · largest ~{Groups.Where(g => !g.IsSolo).Max(g => g.ActiveSize)}");
        if (solo > 0) parts.Add($"{solo} solo");
        return string.Join(" · ", parts);
    }

    internal ThreatTrackerRow? PilotRow(string name) => _rowsByName.GetValueOrDefault(name);

    /// <summary>Replaces the unit list (groups and solo pilots); keeps rows (and expansion state) stable by unit key.</summary>
    public void UpdateGroups(IReadOnlyList<HostileGroupView> groups, IReadOnlyDictionary<long, int> jumpsBySystemId, DateTime nowUtc)
    {
        var visible = new List<ThreatTrackerGroupRow>();
        foreach (var group in groups)
        {
            int? jumps = jumpsBySystemId.TryGetValue(group.LastSighting.SystemId, out var j) ? j : null;
            if (!PassesDistance(group.LastSighting.SystemId, jumps)) continue;
            if (group.MaxScore < _minimumScore) continue;
            var unitKey = string.IsNullOrEmpty(group.UnitKey) ? $"g:{group.Key}" : group.UnitKey;
            if (!_groupsByKey.TryGetValue(unitKey, out var row))
            {
                _groupsByKey[unitKey] = row = new ThreatTrackerGroupRow(this, unitKey);
            }

            row.Update(group, jumps, nowUtc);
            visible.Add(row);
        }

        // Newest sighting first; ties (same minute) by threat.
        visible = visible
            .OrderByDescending(r => TruncateToMinute(r.Group!.LastSighting.TimestampUtc))
            .ThenByDescending(r => r.Score)
            .ToList();
        AssignSections(visible, r => r.Group!.LastSighting.TimestampUtc, (r, s) => r.SectionTitle = s, nowUtc);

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

        var live = groups.Select(g => string.IsNullOrEmpty(g.UnitKey) ? $"g:{g.Key}" : g.UnitKey).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var stale in _groupsByKey.Keys.Where(k => !live.Contains(k)).ToList())
        {
            _groupsByKey.Remove(stale);
        }

        NotifyCounts();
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
        AssignSections(visible, r => r.LastSeenUtc, (r, s) => r.SectionTitle = s, nowUtc);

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
        NotifyCounts();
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

/// <summary>One label/value pair in the profile grid.</summary>
public sealed record ThreatTrackerFact(string Label, string Value);

/// <summary>One hour bar of the activity chart.</summary>
public sealed record ThreatActivityBar(double Height, IBrush Fill, string Tip);

/// <summary>A group member chip: name, score, level colour. Clicking it shows the pilot.</summary>
public sealed class ThreatMemberChip
{
    public required string Name { get; init; }
    public required string ScoreText { get; init; }
    public required IBrush Background { get; init; }
    public bool IsTracked { get; init; }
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
    /// <summary>The pilot has their own watchlist entry (a corporation entry is edited in the watchlist window).</summary>
    public bool IsWatchlisted => _hostile?.Watch is { Kind: ThreatWatchKind.Pilot };
    public string WatchText => _hostile?.Watch switch
    {
        { Kind: ThreatWatchKind.Corporation } c => $"★ [{c.Ticker ?? c.Name}]{(c.Label.Length > 0 ? $" {c.Label}" : string.Empty)}",
        { } w => w.Label.Length > 0 ? $"★ {w.Label}" : "★",
        _ => string.Empty
    };
    public string JumpTooltip => $"Show {LastSystemName} on the map{(Jumps is { } j ? $" · {j}j" : "")}";
    public string CynoText => _hostile?.CynoSuspect is { } s
        ? $"{(s.Strength == CynoSuspicionStrength.Strong ? "Likely" : "Possible")} cyno for {s.LinkedTo}: {string.Join("; ", s.Evidence)}"
        : string.Empty;
    public bool HasCynoSuspect => _hostile?.CynoSuspect is not null;

    private string _sectionTitle = string.Empty;

    /// <summary>Recency header shown above this row when it starts a new bucket ("NOW", "LAST HOUR", "EARLIER").</summary>
    public string SectionTitle
    {
        get => _sectionTitle;
        set { if (_sectionTitle != value) { _sectionTitle = value; Changed(); Changed(nameof(HasSection)); } }
    }

    public bool HasSection => _sectionTitle.Length > 0;
    public IReadOnlyList<ThreatTrackerTag> InlineTags => Tags.Take(3).ToList();
    public string MoreTagsText => Tags.Count > 3 ? $"+{Tags.Count - 3}" : string.Empty;
    public string TagsTooltip => string.Join(", ", Tags.Select(t => t.Text));
    public IReadOnlyList<string> NowReasons { get; private set; } = [];
    public IReadOnlyList<string> KillboardReasons { get; private set; } = [];
    public string KillboardHeader { get; private set; } = string.Empty;
    public bool HasNowReasons => NowReasons.Count > 0;
    public IReadOnlyList<ThreatTrackerFact> ProfileFacts { get; private set; } = [];
    public bool HasActivity => ActivityBars.Count > 0;
    public bool HasProfileFacts => ProfileFacts.Count > 0;

    /// <summary>"KM · final blow" when the pilot is only known from killmails, explaining why they are listed.</summary>

    private static readonly IBrush TrendUpBrush = new ImmutableSolidColorBrush(Color.Parse("#F2622E"));
    private static readonly IBrush TrendDownBrush = new ImmutableSolidColorBrush(Color.Parse("#5FB88A"));
    internal static readonly TimeSpan TrendDisplayTime = TimeSpan.FromMinutes(10);
    internal const int TrendThreshold = 8;
    private int? _previousScore;
    private int _trend;
    private DateTime _trendUntilUtc;

    /// <summary>▲ / ▼ for a few minutes after the score moved a lot (joined up with a fleet, or split off).</summary>
    public string TrendText => _trend > 0 ? " ▲" : _trend < 0 ? " ▼" : string.Empty;
    public IBrush TrendBrush => _trend > 0 ? TrendUpBrush : TrendDownBrush;

    public void AddToWatchlist() => _owner.RequestWatchlist(this, ThreatWatchMode.Priority);
    public void IgnoreName() => _owner.RequestWatchlist(this, ThreatWatchMode.Ignore);
    public void RemoveFromWatchlist() => _owner.RequestWatchlist(this, null);
    public string LastSystemName => _hostile?.LastSighting.SystemName ?? string.Empty;
    public int? Jumps { get; private set; }
    public string JumpsText => Jumps is { } j ? $"{j}j" : string.Empty;
    public string ShipText { get; private set; } = string.Empty;
    public string GroupText { get; private set; } = string.Empty;
    /// <summary>"Size from: killmail in X, 6 on their side · 12m ago": where the "+N" comes from.</summary>
    public string GroupSizeSourceText { get; private set; } = string.Empty;
    public bool HasGroupSizeSource => GroupSizeSourceText.Length > 0;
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
    public IReadOnlyList<ThreatActivityBar> ActivityBars { get; private set; } = [];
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
        // Same size the score uses, so the row and the "why" lines agree.
        GroupText = hostile.ObservedGroupSize > 1 ? $"+{hostile.ObservedGroupSize - 1}" : string.Empty;
        GroupSizeSourceText = string.IsNullOrWhiteSpace(hostile.GroupSizeSource) ? string.Empty
            : hostile.ObservedGroupSize > 1 ? $"Size from: {hostile.GroupSizeSource}" : $"Alone: {hostile.GroupSizeSource}";
        var tags = Profile is null
            ? new List<ThreatTrackerTag>()
            : ThreatClassifier.Visible(Profile.Archetypes).Take(4)
                .Select(a => new ThreatTrackerTag { Text = ThreatClassifier.Describe(a), Background = TagBrush(a) })
                .ToList();
        if (hostile.InCapital)
        {
            tags.Insert(0, new ThreatTrackerTag { Text = "In capital", Background = DangerTagBrush });
        }

        if (hostile.CynoSuspect is { } suspect)
        {
            tags.Insert(0, new ThreatTrackerTag { Text = $"Cyno for {suspect.LinkedTo}?", Background = DangerTagBrush });
        }

        if (hostile.Camp is { } camp)
        {
            tags.Insert(0, new ThreatTrackerTag { Text = $"Camping {camp.SystemName}", Background = DangerTagBrush });
        }

        Tags = tags;
        ActivityBars = BuildActivityBars(Profile?.ActivityByHour, nowUtc.Hour);
        (NowReasons, KillboardReasons, KillboardHeader) = SplitReasons(Profile?.Reasons ?? []);
        ProfileFacts = BuildFacts(Profile, nowUtc);
        Sightings = hostile.RecentSightings.Take(8).Select(s => new ThreatTrackerSighting
        {
            Age = ReportAge(nowUtc - s.TimestampUtc),
            SystemName = s.SystemName,
            Detail = s.Source == HostileSightingSource.Killmail
                ? (s.IsVictim ? "died (killmail)" : $"on killmail, {s.ReportedCount} involved")
                : (s.ReportedCount > 1 ? $"intel, {s.ReportedCount} reported" : "intel")
        }).ToList();
        UpdateTrend(Profile?.Score, nowUtc);
        Age = ReportAge(nowUtc - last.TimestampUtc);
        Changed(string.Empty);
    }

    private void UpdateTrend(int? score, DateTime nowUtc)
    {
        if (score is { } current && _previousScore is { } previous && Math.Abs(current - previous) >= TrendThreshold)
        {
            _trend = Math.Sign(current - previous);
            _trendUntilUtc = nowUtc + TrendDisplayTime;
        }
        else if (nowUtc >= _trendUntilUtc)
        {
            _trend = 0;
        }

        if (score is not null) _previousScore = score;
    }

    internal void RefreshAge(DateTime nowUtc)
    {
        if (_hostile is not null) Age = ReportAge(nowUtc - _hostile.LastSighting.TimestampUtc);
        if (_trend != 0 && nowUtc >= _trendUntilUtc)
        {
            _trend = 0;
            Changed(nameof(TrendText));
        }
    }

    internal static Color ToAvalonia(ThreatLevel level) => level switch
    {
        ThreatLevel.Critical => Color.Parse("#E0245E"),
        ThreatLevel.High => Color.Parse("#F2622E"),
        ThreatLevel.Medium => Color.Parse("#E8C547"),
        ThreatLevel.Low => Color.Parse("#5FB88A"),
        _ => Color.Parse("#566175")
    };

    private static readonly IBrush ActivityBarBrush = new ImmutableSolidColorBrush(Color.Parse("#3F6799"));
    private static readonly IBrush ActivityNowBrush = new ImmutableSolidColorBrush(Color.Parse("#E8C547"));

    internal static IReadOnlyList<ThreatActivityBar> BuildActivityBars(IReadOnlyList<int>? hours, int currentHour)
    {
        if (hours is not { Count: 24 }) return [];
        var peak = Math.Max(1, hours.Max());
        return hours.Select((h, i) => new ThreatActivityBar(2 + 18.0 * h / peak, i == currentHour ? ActivityNowBrush : ActivityBarBrush,
            $"{i:00}:00 UTC · {h} kills")).ToList();
    }

    /// <summary>Splits the score reasons into the live part ("Right now") and the killboard part.</summary>
    internal static (IReadOnlyList<string> Now, IReadOnlyList<string> Killboard, string Header) SplitReasons(IReadOnlyList<string> reasons)
    {
        var now = new List<string>();
        var killboard = new List<string>();
        var header = "Killboard";
        var inNow = false;
        foreach (var reason in reasons)
        {
            if (reason.StartsWith("Capability", StringComparison.Ordinal)) { header = $"Killboard · {reason["Capability".Length..].Trim()}"; inNow = false; continue; }
            if (reason == "Right now") { inNow = true; continue; }
            (inNow ? now : killboard).Add(reason.Trim());
        }

        return (now, killboard, header);
    }

    private static IReadOnlyList<ThreatTrackerFact> BuildFacts(PilotThreatProfile? p, DateTime nowUtc)
    {
        if (p is null) return [];
        var facts = new List<ThreatTrackerFact>
        {
            new("Kills", $"{p.ShipsDestroyed:N0} · {p.ShipsLost:N0} lost · {p.KillsLast7Days}/7d"),
            new("Danger", $"{p.DangerRatio}%{(p.SoloRatio is { } s ? $" · solo {s:P0}" : string.Empty)}")
        };
        if (p.MedianGangSize is { } g) facts.Add(new("Gang", $"~{g:0} typical"));
        if (p.BirthdayUtc is { } b) facts.Add(new("Age", $"{(int)(nowUtc - b).TotalDays:N0} days"));
        if (p.TopShips.Count > 0) facts.Add(new("Ships", string.Join(", ", p.TopShips.Take(4).Select(x => $"{x.Name} ({x.Kills})"))));
        if (p.TopSystems.Count > 0) facts.Add(new("Systems", string.Join(", ", p.TopSystems.Take(4).Select(x => x.Name))));
        facts.Add(new("Data", $"{(p.DeepAnalysisComplete ? "Deep" : "Quick")} · {p.Confidence:P0} confidence"));
        return facts;
    }

    internal static IBrush TagBrushFor(ThreatArchetype archetype) => TagBrush(archetype);
    internal static IBrush DangerTag => DangerTagBrush;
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

    public ThreatTrackerGroupRow(ThreatTrackerViewModel owner, string key)
    {
        _owner = owner;
        Key = key;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>"g:{groupKey}" for groups, "p:{name}" for a pilot on their own (the same key as their pilot trail).</summary>
    public string Key { get; }
    public bool IsSolo => _group?.IsSolo == true;
    public bool IsGroup => !IsSolo;
    public int ActiveSize => _group?.ActiveSize ?? 0;
    /// <summary>"3", or "~3?" when nothing has confirmed they're still together for a while.</summary>
    public string ActiveSizeText => _group is { TogetherConfidence: < 1 } ? $"~{ActiveSize}?" : ActiveSize.ToString(CultureInfo.InvariantCulture);
    public string SizeTooltip { get; private set; } = "Pilots in the group right now";
    /// <summary>The pilot's own row, for a solo unit's portrait.</summary>
    public ThreatTrackerRow? PilotRow => IsSolo && _group is { } g && g.ActiveMembers.Count > 0 ? _owner.PilotRow(g.ActiveMembers[0].Name) : null;
    public string ShipText { get; private set; } = string.Empty;
    public string RosterText { get; private set; } = string.Empty;
    public string RosterMailText { get; private set; } = string.Empty;
    public bool HasRoster => RosterText.Length > 0;
    public IReadOnlyList<ThreatMemberChip> LostChips { get; private set; } = [];
    public bool HasLost => LostChips.Count > 0;
    public HostileGroupView? Group => _group;
    /// <summary>The group's likely FC/leader (or top threat) with a character id, for the zKillboard button.</summary>
    public long? LeaderCharacterId => IsGroup ? _group?.Leader?.Pilot.CharacterId : null;
    public bool HasLeaderLink => LeaderCharacterId is > 0;
    public string LeaderButtonText => _group?.Leader is { } leader ? $"zKill: {leader.Pilot.Name}" : "zKillboard";
    public string LeaderTooltip => _group?.Leader is { } leader
        ? $"Open {leader.Pilot.Name} on zKillboard. Likely FC ({leader.Likelihood:P0}): {(leader.Reasons.Count > 0 ? string.Join("; ", leader.Reasons.Take(3)) : leader.Describe())}"
        : "Open on zKillboard";
    public string Name => _group?.Name ?? string.Empty;
    public int EstimatedSize => _group?.EstimatedSize ?? 0;
    public int Score => _group?.MaxScore ?? 0;
    public string ScoreText => _group is null || _group.Level == ThreatLevel.Unknown ? "…" : Score.ToString(CultureInfo.InvariantCulture);
    public IBrush ScoreBrush => new ImmutableSolidColorBrush(ThreatTrackerRow.ToAvalonia(_group?.Level ?? ThreatLevel.Unknown));
    public string SizeText => _group is null || _group.IsSolo ? string.Empty
        : _group.Roster is { Lost: > 0 } r ? $"· {r.Lost} lost" : string.Empty;
    public IReadOnlyList<string> MemberTagNotes => _group?.MemberTagNotes ?? [];
    /// <summary>Usual members who are elsewhere now ("Name: seen alone in X 5m ago, too far from the group").</summary>
    public IReadOnlyList<string> SplitOffNotes => _group?.SplitOff.Select(kv => $"{kv.Key}: {kv.Value}").ToList() ?? [];
    public bool HasSplitOff => SplitOffNotes.Count > 0;
    public bool HasMemberTagNotes => MemberTagNotes.Count > 0;
    public string CohesionText => _group is null ? string.Empty
        : $"{_group.ActiveMembers.Count} tracked · cohesion {_group.Cohesion:0.#}";
    public IReadOnlyList<ThreatTrackerTag> InlineTags => Tags.Take(3).ToList();
    public string MoreTagsText => Tags.Count > 3 ? $"+{Tags.Count - 3}" : string.Empty;
    public string TagsTooltip => string.Join(", ", Tags.Select(t => t.Text));
    /// <summary>Usual companions not seen this roam (top 8).</summary>
    public IReadOnlyList<ThreatMemberChip> MemberChips { get; private set; } = [];
    public string MoreMembersText { get; private set; } = string.Empty;
    public bool HasMemberChips => MemberChips.Count > 0;
    /// <summary>Pilots seen with them in the current roam.</summary>
    public IReadOnlyList<ThreatMemberChip> SessionChips { get; private set; } = [];
    public bool HasSessionChips => SessionChips.Count > 0;
    public string PreviousRoamText { get; private set; } = string.Empty;
    public bool HasPreviousRoam => PreviousRoamText.Length > 0;
    public IReadOnlyList<ThreatMemberChip> PreviousLostChips { get; private set; } = [];
    public bool HasPreviousLost => PreviousLostChips.Count > 0;
    public string PreviousLostButtonText => IsPreviousLostShown ? "Hide lost" : $"Show {PreviousLostChips.Count} lost";
    private bool _isPreviousLostShown;

    public bool IsPreviousLostShown
    {
        get => _isPreviousLostShown;
        set
        {
            if (_isPreviousLostShown == value) return;
            _isPreviousLostShown = value;
            Changed();
            Changed(nameof(PreviousLostButtonText));
        }
    }

    public IReadOnlyList<ThreatTrackerSighting> EarlierSightings { get; private set; } = [];
    public bool HasEarlierSightings => EarlierSightings.Count > 0;
    public void FocusMember(string name) => _owner.FocusPilot(name);

    private string _sectionTitle = string.Empty;

    public string SectionTitle
    {
        get => _sectionTitle;
        set { if (_sectionTitle != value) { _sectionTitle = value; Changed(); Changed(nameof(HasSection)); } }
    }

    public bool HasSection => _sectionTitle.Length > 0;
    public long LastSystemId => _group?.LastSighting.SystemId ?? 0;
    public string LastSystemName => _group?.LastSighting.SystemName ?? string.Empty;
    public int? Jumps { get; private set; }
    public string JumpsText => Jumps is { } j ? $"{j}j" : string.Empty;
    public string DoctrineText { get; private set; } = string.Empty;
    public string MembersText { get; private set; } = string.Empty;
    public string MovementText => _group?.Movement.Describe() ?? string.Empty;
    public IReadOnlyList<ThreatTrackerTag> Tags { get; private set; } = [];
    public IReadOnlyList<ThreatTrackerSighting> Sightings { get; private set; } = [];
    public string TrailKey => Key;
    public string JumpTooltip => $"Show {LastSystemName} on the map{(Jumps is { } j ? $" · {j}j" : "")}";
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
        ShipText = group.IsSolo && group.LastSighting.ShipTypeId is { } ship ? _owner.ShipNameResolver?.Invoke(ship) ?? string.Empty : string.Empty;
        if (group.Roster is { } roster)
        {
            RosterText = $"known {roster.Known} · active {roster.Active}" + (roster.Lost > 0
                ? $" · lost {roster.Lost}" + (roster.LostPods > 0 ? $" ({roster.LostShips} ship{(roster.LostShips == 1 ? "" : "s")}, {roster.LostPods} pod{(roster.LostPods == 1 ? "" : "s")})" : "")
                : "");
            RosterMailText = roster.LastMailUtc is { } mailAt
                ? $"last kill {ThreatTrackerRow.FormatAge(nowUtc - mailAt)} ago: {roster.LastMailTotal} = {roster.LastMailKnown} known + {roster.LastMailNew} new"
                : string.Empty;
            LostChips = LostChipsFor(roster.Members, nowUtc);
        }
        else
        {
            RosterText = RosterMailText = string.Empty;
            LostChips = [];
        }

        DoctrineText = group.Doctrine.Count == 0 ? "—"
            : string.Join(", ", group.Doctrine.Select(d => $"{_owner.ShipNameResolver?.Invoke(d.ShipTypeId) ?? $"#{d.ShipTypeId}"} ×{d.Count}"));
        var tracked = group.ActiveMembers.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        MembersText = string.Join(", ", group.ActiveMembers.Take(12).Select(m => m.Profile is { } p ? $"{m.Name} ({p.Score})" : m.Name)
            .Concat(group.AllMembers.Where(m => !tracked.Contains(m.Name)).Take(6).Select(m => m.Name)));
        var tags = ThreatClassifier.Visible(group.Archetypes).Take(4)
            .Select(a => new ThreatTrackerTag { Text = ThreatClassifier.Describe(a), Background = ThreatTrackerRow.TagBrushFor(a) })
            .ToList();
        if (group.CapitalsNow > 0)
            tags.Insert(0, new ThreatTrackerTag { Text = group.CapitalsNow == 1 ? "In capital" : $"{group.CapitalsNow} capitals", Background = ThreatTrackerRow.DangerTag });
        if (group.Camp is { } camp) tags.Insert(0, new ThreatTrackerTag { Text = $"Camping {camp.SystemName}", Background = ThreatTrackerRow.DangerTag });
        Tags = tags;
        var inSession = group.SessionMembers.Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        SessionChips = group.SessionMembers.Take(16).Select(TrackedChip).ToList();
        var usual = group.ActiveMembers.Where(m => !inSession.Contains(m.Name)).Select(TrackedChip)
            .Concat(group.AllMembers.Where(m => !tracked.Contains(m.Name)).Select(m => new ThreatMemberChip
            {
                Name = m.Name, ScoreText = "—", Background = new ImmutableSolidColorBrush(Color.Parse("#3A4658"))
            }))
            .ToList();
        MemberChips = usual.Take(UsualShown).ToList();
        MoreMembersText = usual.Count > UsualShown ? $"+{usual.Count - UsualShown} more" : string.Empty;

        if (group.PreviousRoam is { } previous)
        {
            var where = string.IsNullOrWhiteSpace(previous.SystemName) ? "" : $" in {previous.SystemName}";
            var parts = new List<string> { $"~{previous.PeakSize} pilot{(previous.PeakSize == 1 ? "" : "s")}" };
            if (previous.Kills > 0) parts.Add($"{previous.Kills} kill{(previous.Kills == 1 ? "" : "s")}");
            if (previous.Lost > 0) parts.Add($"{previous.Lost} lost");
            PreviousRoamText = $"Earlier roam · {ThreatTrackerRow.FormatAge(nowUtc - previous.EndUtc)} ago{where}: {string.Join(", ", parts)}";
            PreviousLostChips = LostChipsFor(previous.LostMembers, nowUtc);
        }
        else
        {
            PreviousRoamText = string.Empty;
            PreviousLostChips = [];
        }

        SizeTooltip = group.TogetherConfidence < 1 && group.Session is { } s
            ? $"Last seen together {ThreatTrackerRow.FormatAge(nowUtc - s.EndUtc)} ago: they may have split up"
            : "Pilots in the group right now";

        // Current roam first; older sightings go under "earlier".
        var sessionStart = group.Session?.StartUtc ?? DateTime.MaxValue;
        var recent = group.Trail.AsEnumerable().Reverse().Take(8).Select(s => (s.TimestampUtc, Row: new ThreatTrackerSighting
        {
            Age = ThreatTrackerRow.FormatAge(nowUtc - s.TimestampUtc),
            SystemName = s.SystemName,
            Detail = s.Source == HostileSightingSource.Killmail
                ? $"killmail, {s.ReportedCount} involved"
                : s.ReportedCount > 1 ? $"intel, {s.ReportedCount} reported" : "intel"
        })).ToList();
        Sightings = recent.Where(r => r.TimestampUtc >= sessionStart).Select(r => r.Row).ToList();
        EarlierSightings = recent.Where(r => r.TimestampUtc < sessionStart).Select(r => r.Row).ToList();
        Age = ThreatTrackerRow.FormatAge(nowUtc - group.LastSighting.TimestampUtc);
        Changed(string.Empty);
    }

    internal void RefreshAge(DateTime nowUtc)
    {
        if (_group is not null) Age = ThreatTrackerRow.FormatAge(nowUtc - _group.LastSighting.TimestampUtc);
    }

    private const int UsualShown = 8;

    private static ThreatMemberChip TrackedChip(TrackedHostile m) => new()
    {
        Name = m.Name,
        ScoreText = m.Profile is { } p ? p.Score.ToString(CultureInfo.InvariantCulture) : "…",
        Background = new ImmutableSolidColorBrush(ThreatTrackerRow.ToAvalonia(m.Profile?.Level ?? ThreatLevel.Unknown)),
        IsTracked = true
    };

    private static List<ThreatMemberChip> LostChipsFor(IEnumerable<RosterMember> members, DateTime nowUtc) =>
        members.Where(m => m.Status == RosterStatus.Lost).Take(12).Select(m => new ThreatMemberChip
        {
            Name = m.Name ?? $"#{m.CharacterId}",
            ScoreText = m.DiedAtUtc is { } died ? $"{(m.DiedInPod ? "podded" : "died")} {ThreatTrackerRow.FormatAge(nowUtc - died)}" : "lost",
            Background = new ImmutableSolidColorBrush(Color.Parse("#5A2430"))
        }).ToList();

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
