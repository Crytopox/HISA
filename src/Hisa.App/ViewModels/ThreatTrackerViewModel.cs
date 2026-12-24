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

/// <summary>
/// State for the Threat Tracker panel: one entry per threat. A pilot on their own is a pilot entry; pilots flying together
/// are one fleet entry, with any part of the fleet away from it (a scout, stragglers, a squad nearby) listed right under it.
/// Entries are kept by the tracker's unit keys and updated in place, so the list never blinks; when a pilot joins a fleet or
/// leaves it, an open entry or a shown trail follows them. Lives on the UI thread; shared by the docked panel and its pop-out.
/// </summary>
public sealed class ThreatTrackerViewModel : INotifyPropertyChanged
{
    private readonly Dictionary<string, ThreatTrackerRow> _rowsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, ThreatTrackerEntry> _entriesByKey = new(StringComparer.Ordinal);
    private IReadOnlyList<TrackedHostile> _hostiles = [];
    private IReadOnlyList<HostileGroupView> _units = [];
    private IReadOnlyDictionary<long, int> _jumpsBySystemId = new Dictionary<long, int>();
    private int _minimumScore;
    private int _windowMinutes = 60;
    private int _maxJumps;
    private bool _alwaysOnTop = true;
    private bool _anyReported;
    private string? _trailFocusKey;

    /// <summary>The list: every threat once, detached parts of a fleet right under it.</summary>
    public ObservableCollection<ThreatTrackerEntry> Entries { get; } = [];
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
    /// <summary>Raised when the pilot or entry whose trail is drawn on the map changes.</summary>
    public event EventHandler? TrailFocusChanged;
    /// <summary>Raised when a fleet entry opens, so the owner can load long-term movement lazily.</summary>
    public event EventHandler<ThreatTrackerEntry>? GroupExpanded;
    /// <summary>Raised when a pilot's details open, so the owner can load companions lazily.</summary>
    public event EventHandler<ThreatTrackerRow>? RowExpanded;
    /// <summary>Raised when an entry should be scrolled into view (a pilot asked for by name).</summary>
    public event EventHandler<ThreatTrackerEntry>? EntryFocusRequested;

    /// <summary>"p:&lt;name&gt;" for a pilot, the entry's unit key for a fleet or crew, or null when no trail is shown.</summary>
    public string? TrailFocusKey
    {
        get => _trailFocusKey;
        set
        {
            if (!Set(ref _trailFocusKey, value)) return;
            foreach (var row in _rowsByName.Values) row.NotifyTrailChanged();
            foreach (var entry in Entries) entry.NotifyTrailChanged();
            TrailFocusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    internal void ToggleTrail(string key) => TrailFocusKey = _trailFocusKey == key ? null : key;
    internal void OnGroupExpanded(ThreatTrackerEntry entry) => GroupExpanded?.Invoke(this, entry);
    internal void OnRowExpanded(ThreatTrackerRow row) => RowExpanded?.Invoke(this, row);
    internal void RequestNavigate(long systemId) => SystemNavigationRequested?.Invoke(this, systemId);
    internal void RequestNavigate(ThreatTrackerRow row) => SystemNavigationRequested?.Invoke(this, row.LastSystemId);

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

    public string EmptyText => _anyReported ? "No threats match the filters." : "No hostiles reported yet.";
    public bool IsEmpty => Entries.Count == 0;

    /// <summary>"Threats 7 (2 fleets, 5 solo)", plus detached parts of fleets when there are any.</summary>
    public string Summary
    {
        get
        {
            if (Entries.Count == 0) return "No active threats";
            var detached = Entries.Count(e => e.IsDetached);
            var fleets = Entries.Count(e => e.IsGroup && !e.IsDetached);
            var solo = Entries.Count(e => e.IsSolo && !e.IsDetached);
            var parts = new List<string>
            {
                $"{fleets} fleet{(fleets == 1 ? "" : "s")}",
                $"{solo} solo"
            };
            if (detached > 0) parts.Add($"{detached} detached");
            return $"Threats {Entries.Count} ({string.Join(", ", parts)})";
        }
    }

    /// <summary>Opens the entry holding this pilot, with the pilot's details open, and scrolls to it.</summary>
    public void FocusPilot(string name)
    {
        if (!_rowsByName.TryGetValue(name, out var row)) return;
        var entry = EntryOf(name);
        if (entry is null) return;
        row.IsExpanded = true;
        if (entry.IsGroup)
        {
            entry.IsExpanded = true;
            entry.RefreshKeyPilots();
        }

        EntryFocusRequested?.Invoke(this, entry);
    }

    internal ThreatTrackerEntry? EntryOf(string pilotName) =>
        Entries.FirstOrDefault(e => e.Group?.ActiveMembers.Any(m => string.Equals(m.Name, pilotName, StringComparison.OrdinalIgnoreCase)) == true);

    /// <summary>Recency bucket used for the thin section headers in the time-sorted list.</summary>
    internal static string RecencySection(TimeSpan age) =>
        age < TimeSpan.FromMinutes(10) ? "NOW" : age < TimeSpan.FromHours(1) ? "LAST HOUR" : "EARLIER";

    internal ThreatTrackerRow? PilotRow(string name) => _rowsByName.GetValueOrDefault(name);

    /// <summary>Pilot rows on screen (solo entries, a fleet's key pilots), for portraits and tickers.</summary>
    public IEnumerable<ThreatTrackerRow> VisiblePilotRows =>
        Entries.SelectMany(e => e.IsSolo ? e.PilotRow is { } p ? [p] : [] : e.IsExpanded ? e.KeyPilots : []).Distinct();

    public void LoadPreferences(ThreatTrackerPreferences preferences)
    {
        _minimumScore = Math.Clamp(preferences.MinimumScore, 0, 100);
        _windowMinutes = Math.Clamp(preferences.WindowMinutes, 5, 1440);
        _maxJumps = Math.Clamp(preferences.MaxJumps, CurrentMapJumps, 50);
        _alwaysOnTop = preferences.AlwaysOnTop;
        // preferences.ShowGroups (the old Pilots/Fleets tabs) is read and ignored: there is one list now.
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

    /// <summary>
    /// Replaces the list with the tracker's current view: its units (fleets, crews, detached parts, solo pilots) and the
    /// active pilots. A pilot not yet in any unit (the units are recomputed in the background) shows on their own at once.
    /// </summary>
    public void Update(IReadOnlyList<TrackedHostile> hostiles, IReadOnlyList<HostileGroupView>? units, IReadOnlyDictionary<long, int> jumpsBySystemId,
        DateTime nowUtc)
    {
        _hostiles = hostiles;
        _units = units ?? [];
        _jumpsBySystemId = jumpsBySystemId;
        Apply(nowUtc);
    }

    /// <summary>Pilots only (no units yet): each shows on their own.</summary>
    public void Update(IReadOnlyList<TrackedHostile> hostiles, IReadOnlyDictionary<long, int> jumpsBySystemId, DateTime nowUtc) =>
        Update(hostiles, _units, jumpsBySystemId, nowUtc);

    public void RefreshAges(DateTime nowUtc)
    {
        foreach (var row in _rowsByName.Values) row.RefreshAge(nowUtc);
        foreach (var entry in Entries) entry.RefreshAge(nowUtc);
    }

    private void Reapply() => Apply(DateTime.UtcNow);

    private void Apply(DateTime nowUtc)
    {
        // Pilot rows: every active pilot, kept by name (their open state survives moving between entries).
        var hostileByName = new Dictionary<string, TrackedHostile>(StringComparer.OrdinalIgnoreCase);
        foreach (var hostile in _hostiles)
        {
            hostileByName[hostile.Name] = hostile;
            if (!_rowsByName.TryGetValue(hostile.Name, out var row)) _rowsByName[hostile.Name] = row = new ThreatTrackerRow(this, hostile.Name);
            int? pilotJumps = _jumpsBySystemId.TryGetValue(hostile.LastSighting.SystemId, out var pj) ? pj : null;
            row.Update(hostile, pilotJumps, nowUtc);
        }

        foreach (var stale in _rowsByName.Keys.Where(k => !hostileByName.ContainsKey(k)).ToList()) _rowsByName.Remove(stale);

        // Units: the tracker's, then a solo entry for any pilot it has not placed yet.
        var units = _units.ToList();
        var placed = units.SelectMany(u => u.ActiveMembers).Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var hostile in _hostiles.Where(h => !placed.Contains(h.Name))) units.Add(SoloUnit(hostile));
        // A solo unit is shown with the pilot's freshest state.
        units = units.Select(u => u.IsSolo && u.ActiveMembers.Count == 1 && hostileByName.TryGetValue(u.ActiveMembers[0].Name, out var fresh)
                                  && fresh.LastSighting.TimestampUtc > u.LastSighting.TimestampUtc
            ? SoloUnit(fresh, u)
            : u).ToList();

        var passing = new Dictionary<string, (HostileGroupView Unit, int? Jumps)>(StringComparer.Ordinal);
        foreach (var unit in units)
        {
            var key = KeyOf(unit);
            int? jumps = _jumpsBySystemId.TryGetValue(unit.LastSighting.SystemId, out var j) ? j : null;
            if (!PassesDistance(unit.LastSighting.SystemId, jumps) || unit.MaxScore < _minimumScore) continue;
            passing.TryAdd(key, (unit, jumps));
        }

        // Before entries are replaced: what was open, and what the trail followed, by the pilots in it.
        var previous = Entries.ToList();
        var visible = new List<ThreatTrackerEntry>();
        foreach (var (key, (unit, jumps)) in passing)
        {
            if (!_entriesByKey.TryGetValue(key, out var entry)) _entriesByKey[key] = entry = new ThreatTrackerEntry(this, key);
            var parentName = unit.ParentKey is { } parent && passing.TryGetValue(parent, out var p) ? p.Unit.Name : null;
            entry.Update(unit, jumps, nowUtc, parentName);
            visible.Add(entry);
        }

        // Newest sighting first; ties (same minute) by threat. Detached parts go right under their fleet, nearest first.
        var children = visible.Where(e => e.IsDetached).GroupBy(e => e.ParentKey!).ToDictionary(g => g.Key, g => g.OrderBy(e => e.Group!.Detachment?.Jumps ?? 0).ToList());
        var top = visible.Where(e => !e.IsDetached)
            .OrderByDescending(e => TruncateToMinute(e.LastSeenUtc))
            .ThenByDescending(e => e.Score)
            .ThenBy(e => e.Key, StringComparer.Ordinal)
            .ToList();
        string? section = null;
        var ordered = new List<ThreatTrackerEntry>();
        foreach (var entry in top)
        {
            var s = RecencySection(nowUtc - entry.LastSeenUtc);
            entry.SectionTitle = s == section ? string.Empty : s;
            section = s;
            ordered.Add(entry);
            if (children.TryGetValue(entry.Key, out var under))
            {
                foreach (var child in under) child.SectionTitle = string.Empty;
                ordered.AddRange(under);
            }
        }

        // Carry-over: an entry that went away (absorbed into a fleet, or a fleet that broke up) hands its open state and
        // its trail to the entry now holding most of its pilots.
        foreach (var gone in previous.Where(p => !ordered.Contains(p)))
        {
            var wasOpen = gone.IsGroup && gone.IsExpanded;
            var hadTrail = _trailFocusKey == gone.TrailKey && gone.IsGroup;
            if (!wasOpen && !hadTrail) continue;
            var names = gone.MemberNames;
            var heir = ordered.Select(e => (Entry: e, Shared: e.MemberNames.Count(names.Contains)))
                .Where(x => x.Shared > 0).OrderByDescending(x => x.Shared).Select(x => x.Entry).FirstOrDefault();
            if (heir is null) continue;
            if (wasOpen)
            {
                if (heir.IsGroup) heir.IsExpanded = true;
                else if (heir.PilotRow is { } pilot) pilot.IsExpanded = true;
            }

            if (hadTrail) TrailFocusKey = heir.TrailKey;
        }

        // A solo pilot's open details follow them into a fleet: the fleet opens with them among its key pilots.
        foreach (var entry in ordered.Where(e => e.IsGroup && !e.IsExpanded && e.MemberNames.Any(n => _rowsByName.TryGetValue(n, out var r) && r.IsExpanded
                     && previous.Any(p => p.IsSolo && p.PilotRow == r))))
        {
            entry.IsExpanded = true;
        }

        foreach (var entry in ordered) entry.RefreshKeyPilots();

        for (var i = Entries.Count - 1; i >= 0; i--)
        {
            if (!ordered.Contains(Entries[i])) Entries.RemoveAt(i);
        }

        for (var i = 0; i < ordered.Count; i++)
        {
            var current = Entries.IndexOf(ordered[i]);
            if (current < 0) Entries.Insert(i, ordered[i]);
            else if (current != i) Entries.Move(current, i);
        }

        foreach (var stale in _entriesByKey.Keys.Where(k => !passing.ContainsKey(k)).ToList()) _entriesByKey.Remove(stale);

        _anyReported = units.Count > 0;
        OnPropertyChanged(nameof(EmptyText));
        OnPropertyChanged(nameof(IsEmpty));
        OnPropertyChanged(nameof(Summary));
    }

    private static string KeyOf(HostileGroupView unit) => string.IsNullOrEmpty(unit.UnitKey)
        ? unit.IsSolo && unit.ActiveMembers.Count > 0 ? $"p:{unit.ActiveMembers[0].Name}" : $"g:{unit.Key}"
        : unit.UnitKey;

    /// <summary>A pilot on their own, as the tracker would list them.</summary>
    private static HostileGroupView SoloUnit(TrackedHostile hostile, HostileGroupView? from = null) => new()
    {
        Key = hostile.CharacterId ?? 0,
        UnitKey = from?.UnitKey is { Length: > 0 } k ? k : $"p:{hostile.Name}",
        IsSolo = true,
        Name = hostile.Name,
        ActiveMembers = [hostile],
        ActiveSize = 1,
        EstimatedSize = 1,
        MaxScore = hostile.Profile?.Score ?? 0,
        Level = hostile.Profile?.Level ?? ThreatLevel.Unknown,
        Archetypes = hostile.Profile?.Archetypes ?? ThreatArchetype.None,
        LastSighting = hostile.LastSighting,
        Trail = from?.Trail ?? [],
        Movement = from?.Movement ?? new(),
        Session = from?.Session,
        PreviousRoam = from?.PreviousRoam,
        Camp = hostile.Camp,
        ParentKey = from?.ParentKey,
        Detachment = from?.Detachment,
        ReleasedFrom = from?.ReleasedFrom,
        FleetKey = from?.FleetKey
    };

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
    /// <summary>Old Pilots/Fleets tab choice; read from saved settings and ignored.</summary>
    public bool ShowGroups { get; set; }
}

public sealed record ThreatTrackerTag
{
    public required string Text { get; init; }
    public required string ColorRole { get; init; }
    public IBrush Background => ThemeResources.Brush(ColorRole == "Text.Secondary" ? "Surface.Secondary" : ColorRole + "Surface");
    public IBrush Foreground => ThemeResources.Brush(ColorRole);
}

/// <summary>One label/value pair in the profile grid.</summary>
public sealed record ThreatTrackerFact(string Label, string Value);

/// <summary>One hour bar of the activity chart.</summary>
public sealed record ThreatActivityBar(double Height, IBrush Fill, string Tip);

public sealed record ThreatTrackerSighting
{
    public required string Age { get; init; }
    public required string SystemName { get; init; }
    public required string Detail { get; init; }
}

public sealed class ThreatTrackerRow : INotifyPropertyChanged
{
    // Immutable brushes carry no thread affinity, so rows can be built off the UI thread (and in tests).
    internal const string DangerTagRole = "Status.Error";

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
    public IBrush ScoreBrush => ToAvalonia(Profile is null ? ThreatLevel.Unknown : Profile.Level);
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

    private string _roleText = string.Empty;

    /// <summary>Why the pilot is named on a fleet entry ("FC", "★ watchlist", "cyno?"); empty on their own.</summary>
    public string RoleText
    {
        get => _roleText;
        set { if (_roleText != value) { _roleText = value; Changed(); Changed(nameof(HasRole)); } }
    }

    public bool HasRole => _roleText.Length > 0;
    public IReadOnlyList<ThreatTrackerTag> InlineTags { get; private set; } = [];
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

    private static readonly IBrush TrendUpBrush = ThemeResources.Brush("Threat.High");
    private static readonly IBrush TrendDownBrush = ThemeResources.Brush("Threat.Low");
    internal static readonly TimeSpan TrendDisplayTime = TimeSpan.FromMinutes(10);
    internal const int TrendThreshold = 8;
    private int? _previousScore;
    private int _trend;
    private DateTime _trendUntilUtc;

    /// <summary>▲ / ▼ for a few minutes after the score moved a lot (joined up with a fleet, or split off).</summary>
    public string TrendText => _trend > 0 ? " ▲" : _trend < 0 ? " ▼" : string.Empty;
    public IBrush TrendBrush => _trend > 0 ? TrendUpBrush : TrendDownBrush;

    public void AddToWatchlist() => _owner.RequestWatchlist(this, ThreatWatchMode.Priority);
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
    public IReadOnlyList<string> Signals { get; private set; } = [];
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
                .Select(a => new ThreatTrackerTag { Text = ThreatClassifier.Describe(a), ColorRole = TagRole(a) })
                .ToList();
        if (hostile.InCapital)
        {
            tags.Insert(0, new ThreatTrackerTag { Text = "In capital", ColorRole = DangerTagRole });
        }

        if (hostile.CynoSuspect is { } suspect)
        {
            tags.Insert(0, new ThreatTrackerTag { Text = $"Cyno for {suspect.LinkedTo}?", ColorRole = DangerTagRole });
        }

        if (hostile.Camp is { } camp)
        {
            tags.Insert(0, new ThreatTrackerTag { Text = $"Camping {camp.SystemName}", ColorRole = DangerTagRole });
        }

        Tags = ListUpdates.Keep(Tags, tags);
        InlineTags = ListUpdates.Keep(InlineTags, tags.Take(3).ToList());
        ActivityBars = ListUpdates.Keep(ActivityBars, BuildActivityBars(Profile?.ActivityByHour, nowUtc.Hour));
        (var nowReasons, var killboardReasons, KillboardHeader) = SplitReasons(Profile?.Reasons ?? []);
        NowReasons = ListUpdates.Keep(NowReasons, nowReasons);
        KillboardReasons = ListUpdates.Keep(KillboardReasons, killboardReasons);
        Signals = ListUpdates.Keep(Signals, Profile?.Signals ?? []);
        ProfileFacts = ListUpdates.Keep(ProfileFacts, BuildFacts(Profile, nowUtc));
        Sightings = ListUpdates.Keep(Sightings, hostile.RecentSightings.Take(8).Select(s => new ThreatTrackerSighting
        {
            Age = ReportAge(nowUtc - s.TimestampUtc),
            SystemName = s.SystemName,
            Detail = s.Source == HostileSightingSource.Killmail
                ? (s.IsVictim ? "died (killmail)" : $"on killmail, {s.ReportedCount} involved")
                : (s.ReportedCount > 1 ? $"intel, {s.ReportedCount} reported" : "intel")
        }).ToList());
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

    internal static IBrush ToAvalonia(ThreatLevel level) => level switch
    {
        ThreatLevel.Critical => ThemeResources.Brush("Threat.Critical"),
        ThreatLevel.High => ThemeResources.Brush("Threat.High"),
        ThreatLevel.Medium => ThemeResources.Brush("Threat.Medium"),
        ThreatLevel.Low => ThemeResources.Brush("Threat.Low"),
        _ => ThemeResources.Brush("Status.Unknown")
    };

    private static readonly IBrush ActivityBarBrush = ThemeResources.Brush("Status.Info");
    private static readonly IBrush ActivityNowBrush = ThemeResources.Brush("Threat.Medium");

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

    internal static string FormatAge(TimeSpan age) => ReportAge(age);

    internal static string TagRole(ThreatArchetype archetype) => archetype switch
    {
        ThreatArchetype.HotDropper or ThreatArchetype.BlackOps or ThreatArchetype.Capital or ThreatArchetype.CynoAlt
            or ThreatArchetype.Hunter or ThreatArchetype.MiningHunter => DangerTagRole,
        ThreatArchetype.Solo or ThreatArchetype.SmallGang or ThreatArchetype.NanoGang or ThreatArchetype.MediumGang
            or ThreatArchetype.LargeFleet or ThreatArchetype.Ganker => "Status.Info",
        ThreatArchetype.Explorer or ThreatArchetype.Pve => "Status.Success",
        _ => "Text.Secondary"
    };

    private static string ReportAge(TimeSpan age) => age.TotalMinutes < 1 ? "now"
        : age.TotalHours < 1 ? $"{(int)age.TotalMinutes}m"
        : age.TotalDays < 1 ? $"{(int)age.TotalHours}h"
        : $"{(int)age.TotalDays}d";

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>
/// One threat in the list: a pilot on their own (shown with the pilot's full details), or a fleet or crew (shown by its
/// numbers and ship composition, with only its few most relevant pilots by name). A part of a fleet away from its main body
/// is its own entry, indented right under the fleet.
/// </summary>
public sealed class ThreatTrackerEntry : INotifyPropertyChanged
{
    private const int KeyPilotsShown = 6;
    private readonly ThreatTrackerViewModel _owner;
    private HostileGroupView? _group;
    private bool _isExpanded;
    private string _age = string.Empty;
    private string _membership = string.Empty;
    private string _stagingText = string.Empty;
    private bool _parentShown;

    public ThreatTrackerEntry(ThreatTrackerViewModel owner, string key)
    {
        _owner = owner;
        Key = key;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The tracker's unit key: "p:{name}" for a pilot on their own, "g:{key}" for a crew, "f:..." for a fleet.</summary>
    public string Key { get; }
    public HostileGroupView? Group => _group;
    public bool IsSolo => _group?.IsSolo == true;
    public bool IsGroup => !IsSolo;
    /// <summary>The pilot's own row (solo entries).</summary>
    public ThreatTrackerRow? PilotRow => IsSolo && _group is { ActiveMembers.Count: > 0 } g ? _owner.PilotRow(g.ActiveMembers[0].Name) : null;
    public IReadOnlyList<string> MemberNames => _group?.ActiveMembers.Select(m => m.Name).ToList() ?? [];
    public DateTime LastSeenUtc => IsSolo && PilotRow is { } p ? p.LastSeenUtc : _group?.LastSighting.TimestampUtc ?? DateTime.MinValue;

    // Detached part of a fleet: indented under it, with what it is doing there.
    public string? ParentKey => _group?.ParentKey;
    /// <summary>A part of a fleet away from it, shown under that fleet (when the fleet itself is listed).</summary>
    public bool IsDetached => _group?.ParentKey is not null && _parentShown;
    public Avalonia.Thickness IndentMargin => IsDetached ? new Avalonia.Thickness(14, 0, 0, 0) : default;
    public string DetachText { get; private set; } = string.Empty;
    public string DetachTooltip { get; private set; } = string.Empty;
    public bool HasDetachText => DetachText.Length > 0;

    public int ActiveSize => _group?.ActiveSize ?? 0;
    /// <summary>"3", or "~3?" when nothing has confirmed they're still together for a while.</summary>
    public string ActiveSizeText => _group is { TogetherConfidence: < 1 } ? $"~{ActiveSize}?" : ActiveSize.ToString(CultureInfo.InvariantCulture);
    public string SizeTooltip { get; private set; } = "Pilots in the group right now";
    public string ShipText { get; private set; } = string.Empty;
    public string RosterText { get; private set; } = string.Empty;
    public string RosterMailText { get; private set; } = string.Empty;
    public bool HasRoster => RosterText.Length > 0;
    /// <summary>"~171 now (150-171) · 47 tracked · 3 detached".</summary>
    public string SizeLineText { get; private set; } = string.Empty;
    /// <summary>"Destroyers 140 · Battlecruisers 12 · Logistics 5".</summary>
    public string CompositionText { get; private set; } = string.Empty;
    public bool HasComposition => CompositionText.Length > 0;
    /// <summary>The fleet's likely FC and why: "FC: Name (56%) · flies Monitors".</summary>
    public string LeaderText { get; private set; } = string.Empty;
    public bool HasLeader => LeaderText.Length > 0;
    /// <summary>The group's likely FC/leader with a character id, for the zKillboard button.</summary>
    public long? LeaderCharacterId => IsGroup ? _group?.Leader?.Pilot.CharacterId : null;
    public bool HasLeaderLink => LeaderCharacterId is > 0;
    public string LeaderButtonText => _group?.Leader is { } leader ? $"zKill: {leader.Pilot.Name}" : "zKillboard";
    public string LeaderTooltip => _group?.Leader is { } leader
        ? $"Open {leader.Pilot.Name} on zKillboard. Likely FC ({leader.Likelihood:P0}): {(leader.Reasons.Count > 0 ? string.Join("; ", leader.Reasons.Take(3)) : leader.Describe())}"
        : "Open on zKillboard";
    public string Name => _group?.Name ?? string.Empty;
    public int Score => _group?.MaxScore ?? 0;
    public string ScoreText => _group is null || _group.Level == ThreatLevel.Unknown ? "…" : Score.ToString(CultureInfo.InvariantCulture);
    public IBrush ScoreBrush => ThreatTrackerRow.ToAvalonia(_group?.Level ?? ThreatLevel.Unknown);
    public string SizeText => _group is null || _group.IsSolo ? string.Empty
        : _group.Roster is { Lost: > 0 } r ? $"· {r.Lost} lost" : string.Empty;
    public IReadOnlyList<string> MemberTagNotes { get; private set; } = [];
    public bool HasMemberTagNotes => MemberTagNotes.Count > 0;
    public IReadOnlyList<ThreatTrackerTag> InlineTags { get; private set; } = [];
    public string MoreTagsText => Tags.Count > 3 ? $"+{Tags.Count - 3}" : string.Empty;
    public string TagsTooltip => string.Join(", ", Tags.Select(t => t.Text));

    /// <summary>The few pilots worth naming: the FC, watchlisted pilots, a cyno or scout, capitals and Black Ops, the top threats,
    /// and anyone whose details are open. Each opens to the pilot's full details.</summary>
    public IReadOnlyList<ThreatTrackerRow> KeyPilots { get; private set; } = [];
    public bool HasKeyPilots => KeyPilots.Count > 0;
    /// <summary>"+41 more tracked" for the members not named.</summary>
    public string MorePilotsText { get; private set; } = string.Empty;
    public string PreviousRoamText { get; private set; } = string.Empty;
    public bool HasPreviousRoam => PreviousRoamText.Length > 0;

    public IReadOnlyList<ThreatTrackerSighting> EarlierSightings { get; private set; } = [];
    public bool HasEarlierSightings => EarlierSightings.Count > 0;
    public void FocusMember(string name) => _owner.FocusPilot(name);

    private string _sectionTitle = string.Empty;

    /// <summary>Recency header shown above this entry when it starts a new bucket ("NOW", "LAST HOUR", "EARLIER").</summary>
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
    public string MovementText => _group?.Movement.Describe() ?? string.Empty;
    public IReadOnlyList<ThreatTrackerTag> Tags { get; private set; } = [];
    public IReadOnlyList<ThreatTrackerSighting> Sightings { get; private set; } = [];
    /// <summary>Same key as the pilot's own trail for a solo entry, the unit key for a fleet.</summary>
    public string TrailKey => IsSolo && _group is { ActiveMembers.Count: > 0 } g ? $"p:{g.ActiveMembers[0].Name}" : Key;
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
            if (value)
            {
                RefreshKeyPilots();
                _owner.OnGroupExpanded(this);
            }
        }
    }

    public void ToggleTrail() => _owner.ToggleTrail(TrailKey);
    public void NavigateToSystem() => _owner.RequestNavigate(LastSystemId);

    internal void NotifyTrailChanged()
    {
        Changed(nameof(IsTrailShown));
        Changed(nameof(TrailButtonText));
    }

    /// <param name="parentName">The fleet this part is detached from, when that fleet is listed too.</param>
    internal void Update(HostileGroupView group, int? jumps, DateTime nowUtc, string? parentName)
    {
        _group = group;
        _parentShown = parentName is not null;
        Jumps = jumps;
        string ShipName(int id) => _owner.ShipNameResolver?.Invoke(id) ?? $"#{id}";
        ShipText = group.IsSolo
            ? group.LastSighting.ShipTypeId is { } ship ? _owner.ShipNameResolver?.Invoke(ship) ?? string.Empty : string.Empty
            : string.Join(", ", group.Doctrine.Take(2).Select(d => $"{ShipName(d.ShipTypeId)} ×{d.Count}"));

        if (group.Detachment is { } detachment)
        {
            DetachText = $"↳ {detachment.Describe(parentName ?? "a fleet")}";
            DetachTooltip = string.Join("; ", detachment.Reasons.DefaultIfEmpty("away from the fleet's main body"));
        }
        else if (group.ReleasedFrom is not null)
        {
            DetachText = "Linked to a fleet, but too far from it to count as part of it";
            DetachTooltip = string.Empty;
        }
        else
        {
            DetachText = DetachTooltip = string.Empty;
        }

        if (group.Roster is { } roster)
        {
            RosterText = $"known {roster.Known} · active {roster.Active}" + (roster.Lost > 0
                ? $" · lost {roster.Lost}" + (roster.LostPods > 0 ? $" ({roster.LostShips} ship{(roster.LostShips == 1 ? "" : "s")}, {roster.LostPods} pod{(roster.LostPods == 1 ? "" : "s")})" : "")
                : "");
            RosterMailText = roster.LastMailUtc is { } mailAt
                ? $"last kill {ThreatTrackerRow.FormatAge(nowUtc - mailAt)} ago: {roster.LastMailTotal} = {roster.LastMailKnown} known + {roster.LastMailNew} new"
                : string.Empty;
        }
        else
        {
            RosterText = RosterMailText = string.Empty;
        }

        var range = group.SizeRange is { Max: > 0 } r2 && r2.Min != r2.Max ? $" ({r2})" : string.Empty;
        SizeLineText = group.IsSolo ? string.Empty
            : $"~{group.ActiveSize} now{range} · {group.ActiveMembers.Count} tracked{(group.EstimatedSize > group.ActiveSize ? $" · up to {group.EstimatedSize} seen" : "")}";
        CompositionText = string.Join(" · ", group.HullClasses.Take(6).Select(c => $"{c.Class} {c.Count}"));
        LeaderText = !group.IsSolo && group.Leader is { } lead
            ? $"FC: {lead.Pilot.Name} ({lead.Likelihood:P0}) · {(lead.Reasons.Count > 0 ? lead.Reasons[0] : lead.Describe())}"
            : string.Empty;
        DoctrineText = group.Doctrine.Count == 0 ? "—"
            : string.Join(", ", group.Doctrine.Take(8).Select(d => $"{ShipName(d.ShipTypeId)} ×{d.Count}"))
              + (group.Doctrine.Count > 8 ? $" +{group.Doctrine.Count - 8} more types" : string.Empty);
        var tags = ThreatClassifier.Visible(group.Archetypes).Take(4)
            .Select(a => new ThreatTrackerTag { Text = ThreatClassifier.Describe(a), ColorRole = ThreatTrackerRow.TagRole(a) })
            .ToList();
        if (group.CapitalsNow > 0)
            tags.Insert(0, new ThreatTrackerTag { Text = group.CapitalsNow == 1 ? "In capital" : $"{group.CapitalsNow} capitals", ColorRole = ThreatTrackerRow.DangerTagRole });
        if (group.Camp is { } camp) tags.Insert(0, new ThreatTrackerTag { Text = $"Camping {camp.SystemName}", ColorRole = ThreatTrackerRow.DangerTagRole });
        Tags = ListUpdates.Keep(Tags, tags);
        InlineTags = ListUpdates.Keep(InlineTags, tags.Take(3).ToList());

        if (group.PreviousRoam is { } previous)
        {
            var where = string.IsNullOrWhiteSpace(previous.SystemName) ? "" : $" in {previous.SystemName}";
            var parts = new List<string> { $"~{previous.PeakSize} pilot{(previous.PeakSize == 1 ? "" : "s")}" };
            if (previous.Kills > 0) parts.Add($"{previous.Kills} kill{(previous.Kills == 1 ? "" : "s")}");
            if (previous.Lost > 0) parts.Add($"{previous.Lost} lost");
            PreviousRoamText = $"Earlier roam · {ThreatTrackerRow.FormatAge(nowUtc - previous.EndUtc)} ago{where}: {string.Join(", ", parts)}";
        }
        else
        {
            PreviousRoamText = string.Empty;
        }

        SizeTooltip = group.TogetherConfidence < 1 && group.Session is { } s
            ? $"Last seen together {ThreatTrackerRow.FormatAge(nowUtc - s.EndUtc)} ago: they may have split up"
            : "Pilots in the group right now";

        // Current roam first; older sightings go under "earlier".
        var sessionStart = group.Session?.StartUtc ?? DateTime.MaxValue;
        var recent = group.Trail.AsEnumerable().Reverse().Take(8).Select(t => (t.TimestampUtc, Row: new ThreatTrackerSighting
        {
            Age = ThreatTrackerRow.FormatAge(nowUtc - t.TimestampUtc),
            SystemName = t.SystemName,
            Detail = t.Source == HostileSightingSource.Killmail
                ? $"killmail, {t.ReportedCount} involved"
                : t.ReportedCount > 1 ? $"intel, {t.ReportedCount} reported" : "intel"
        })).ToList();
        Sightings = ListUpdates.Keep(Sightings, recent.Where(x => x.TimestampUtc >= sessionStart).Select(x => x.Row).ToList());
        EarlierSightings = ListUpdates.Keep(EarlierSightings, recent.Where(x => x.TimestampUtc < sessionStart).Select(x => x.Row).ToList());
        MemberTagNotes = ListUpdates.Keep(MemberTagNotes, group.MemberTagNotes);
        Age = ThreatTrackerRow.FormatAge(nowUtc - LastSeenUtc);
        Changed(string.Empty);
    }

    /// <summary>Picks the pilots named on a fleet entry (and marks why each is named). Cheap; only shown when open.</summary>
    internal void RefreshKeyPilots()
    {
        if (_group is null || IsSolo)
        {
            if (KeyPilots.Count > 0) { KeyPilots = []; MorePilotsText = string.Empty; Changed(nameof(KeyPilots)); Changed(nameof(HasKeyPilots)); }
            return;
        }

        var leaderId = _group.Leader?.Pilot.CharacterId;
        var picked = new List<(ThreatTrackerRow Row, int Rank, string Role)>();
        foreach (var member in _group.ActiveMembers)
        {
            if (_owner.PilotRow(member.Name) is not { } row) continue;
            var (rank, role) = Relevance(member, leaderId);
            if (row.IsExpanded) rank = Math.Max(rank, 1);
            if (rank > 0) picked.Add((row, rank, role));
        }

        var expanded = picked.Where(p => p.Row.IsExpanded).ToList();
        var shown = picked.OrderByDescending(p => p.Rank).ThenByDescending(p => p.Row.Score).Take(KeyPilotsShown)
            .Concat(expanded).DistinctBy(p => p.Row).ToList();
        foreach (var p in shown) p.Row.RoleText = p.Role;
        KeyPilots = ListUpdates.Keep(KeyPilots, shown.Select(p => p.Row).ToList());
        var others = _group.ActiveMembers.Count - KeyPilots.Count;
        MorePilotsText = others > 0 ? $"+{others} more tracked pilot{(others == 1 ? "" : "s")}" : string.Empty;
        Changed(nameof(KeyPilots));
        Changed(nameof(HasKeyPilots));
        Changed(nameof(MorePilotsText));
    }

    /// <summary>Why a member is worth naming, strongest first (0: not on their own).</summary>
    private static (int Rank, string Role) Relevance(TrackedHostile m, long? leaderId)
    {
        if (leaderId is { } id && m.CharacterId == id) return (100, "FC");
        if (m.Watch is { Mode: ThreatWatchMode.Priority } w) return (90, w.Label.Length > 0 ? $"★ {w.Label}" : "★ watchlist");
        if (m.CynoSuspect is not null) return (80, "cyno?");
        if (m.InCapital) return (70, "capital");
        if (m.Profile is { } p && (p.Archetypes & ThreatArchetype.BlackOps) != 0) return (60, "Black Ops");
        if (m.LastSighting.KillmailRole is { Length: > 0 } role && role != "final blow" && role != "top damage") return (50, role);
        if (m.Profile is { Score: >= 70 } high) return (40, $"threat {high.Score}");
        return (0, string.Empty);
    }

    internal void RefreshAge(DateTime nowUtc)
    {
        if (_group is not null) Age = ThreatTrackerRow.FormatAge(nowUtc - LastSeenUtc);
    }

    private void Changed([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}
