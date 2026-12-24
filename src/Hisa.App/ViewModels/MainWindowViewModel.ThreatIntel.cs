using System.ComponentModel;
using Avalonia.Threading;
using Hisa.Core.Abstractions;
using Hisa.Core.Models;
using Hisa.Core.ThreatIntel;

namespace Hisa.App;

public sealed partial class MainWindowViewModel
{
    private const string ThreatIntelEnabledKey = "ThreatIntel.Enabled";
    private const string ThreatIntelDeepAnalysisKey = "ThreatIntel.DeepAnalysis";
    private const string ThreatIntelRetentionDaysKey = "ThreatIntel.RetentionDays";
    private const string ShowThreatBadgesKey = "Map.ShowThreatBadges";
    private const string ThreatTrackerModeKey = "ThreatTracker.Mode";
    private const string ThreatTrackerPreferencesKey = "ThreatTracker.Preferences";
    private const string ThreatTrackerPlacementKey = "Window.ThreatTracker.Placement";
    private const string ThreatTrackerDockWidthKey = "ThreatTracker.DockWidth";
    private const int MaxJumpSearchDepth = 50;

    private IHostileTracker? _hostileTracker;
    private IPilotProfileService? _pilotProfileService;
    private DispatcherTimer? _threatTrackerTimer;
    private IReadOnlyDictionary<long, SystemThreatSummary> _intelThreatByNodeId = new Dictionary<long, SystemThreatSummary>();
    private bool _threatIntelEnabled = true;
    private bool _threatIntelDeepAnalysis = true;
    private int _threatIntelRetentionDays = Hisa.Data.Database.ThreatIntelStore.DefaultRetentionDays;
    private bool _showThreatBadges = true;
    private ThreatTrackerMode _threatTrackerMode = ThreatTrackerMode.Docked;
    private bool _threatTrackerRowsDeferred;
    private double _threatTrackerDockWidth = 320;
    private bool _threatTrackerRefreshQueued;
    private (MapGraph Graph, Dictionary<long, List<long>> Adjacency)? _jumpAdjacency;

    public ThreatTrackerViewModel ThreatTracker { get; } = new();

    public IReadOnlyDictionary<long, SystemThreatSummary> IntelThreatByNodeIdForView => _intelThreatByNodeId;

    /// <summary>Chat intel hostile counts plus systems marked only by a scored threat (see RebuildIntelThreatForView).</summary>
    private IReadOnlyDictionary<long, int> _intelHostileScoresWithThreatsForView = new Dictionary<long, int>();

    private const string ThreatAlertSeededKey = "ThreatIntel.WatchlistAlertSeeded";
    private const string ThreatAlertSplitKey = "ThreatIntel.ThreatAlertRulesSplit";
    private static readonly TimeSpan PendingThreatAlertWindow = TimeSpan.FromMinutes(3);
    private IReadOnlyList<ThreatTrailPoint>? _threatTrail;
    private string _threatTrailLabel = string.Empty;
    private IThreatWatchlist? _threatWatchlist;
    private readonly List<WeakReference<IntelOverlayHostileCard>> _threatChipCards = [];
    private readonly List<WeakReference<IntelOverlayCard>> _threatHeaderCards = [];
    private readonly Dictionary<string, DateTime> _pendingThreatAlerts = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>One alert per tracker entry: decides when an entry alerts again.</summary>
    private readonly EntryAlertGate _threatAlertGate = new();

    /// <summary>Trail of the pilot or group focused in the Threat Tracker, oldest first.</summary>
    public IReadOnlyList<ThreatTrailPoint>? ThreatTrailForView => _threatTrail;

    /// <summary>Name drawn at the end of the focused trail.</summary>

    public IThreatWatchlist? ThreatWatchlist => _threatWatchlist;

    /// <summary>Raised when the Threat Tracker asks to open the watchlist editor.</summary>
    public event EventHandler? ThreatWatchlistEditorRequested;

    /// <summary>Raised when the tracker mode changes, so the window can show/hide the pop-out.</summary>
    public event EventHandler? ThreatTrackerModeChanged;

    public bool ThreatIntelEnabled
    {
        get => _threatIntelEnabled;
        set
        {
            if (!SetProperty(ref _threatIntelEnabled, value)) return;
            if (!_isInitializing) _ = _settingsService.SetAsync(ThreatIntelEnabledKey, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowThreatBadgesOnMap)));
            QueueThreatTrackerRefresh();
        }
    }

    public bool ThreatIntelDeepAnalysis
    {
        get => _threatIntelDeepAnalysis;
        set
        {
            if (!SetProperty(ref _threatIntelDeepAnalysis, value)) return;
            if (!_isInitializing) _ = _settingsService.SetAsync(ThreatIntelDeepAnalysisKey, value);
        }
    }

    public int ThreatIntelRetentionDays
    {
        get => _threatIntelRetentionDays;
        set
        {
            if (!SetProperty(ref _threatIntelRetentionDays, Math.Clamp(value, 1, 365))) return;
            if (!_isInitializing) _ = _settingsService.SetAsync(ThreatIntelRetentionDaysKey, _threatIntelRetentionDays);
        }
    }

    public bool ShowThreatBadges
    {
        get => _showThreatBadges;
        set
        {
            if (!SetProperty(ref _showThreatBadges, value)) return;
            if (!_isInitializing) _ = _settingsService.SetAsync(ShowThreatBadgesKey, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ShowThreatBadgesOnMap)));
        }
    }

    public bool ShowThreatBadgesOnMap => _threatIntelEnabled && _showThreatBadges;

    public ThreatTrackerMode ThreatTrackerMode
    {
        get => _threatTrackerMode;
        set
        {
            if (!SetProperty(ref _threatTrackerMode, value)) return;
            if (!_isInitializing) _ = _settingsService.SetAsync(ThreatTrackerModeKey, value);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsThreatTrackerDocked)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsThreatTrackerOpen)));
            ThreatTrackerModeChanged?.Invoke(this, EventArgs.Empty);
            QueueThreatTrackerRefresh();
        }
    }

    public bool IsThreatTrackerDocked => _threatTrackerMode == ThreatTrackerMode.Docked;

    /// <summary>Two-way toggle for the activity strip: opens docked (or floating, if that was last used).</summary>
    public bool IsThreatTrackerOpen
    {
        get => _threatTrackerMode != ThreatTrackerMode.Hidden;
        set
        {
            if (value == IsThreatTrackerOpen) return;
            ThreatTrackerMode = value ? _lastOpenThreatTrackerMode : ThreatTrackerMode.Hidden;
        }
    }

    private ThreatTrackerMode _lastOpenThreatTrackerMode = ThreatTrackerMode.Docked;

    public double ThreatTrackerDockWidth
    {
        get => _threatTrackerDockWidth;
        set
        {
            SetProperty(ref _threatTrackerDockWidth, Math.Clamp(value, 200, 640));
        }
    }

    /// <summary>Saves the docked width; called once a resize drag ends rather than on every pointer move.</summary>
    public void PersistThreatTrackerDockWidth() => _ = _settingsService.SetAsync(ThreatTrackerDockWidthKey, _threatTrackerDockWidth);

    public void DockThreatTracker() => ThreatTrackerMode = _lastOpenThreatTrackerMode = ThreatTrackerMode.Docked;
    public void PopOutThreatTracker() => ThreatTrackerMode = _lastOpenThreatTrackerMode = ThreatTrackerMode.Floating;
    public void HideThreatTracker() => ThreatTrackerMode = ThreatTrackerMode.Hidden;

    public Task<WindowPlacementState?> GetThreatTrackerPlacementAsync() => _settingsService.GetAsync<WindowPlacementState>(ThreatTrackerPlacementKey);
    public Task SaveThreatTrackerPlacementAsync(WindowPlacementState placement) => _settingsService.SetAsync(ThreatTrackerPlacementKey, placement);

    private void AttachThreatIntel(IHostileTracker hostileTracker, IPilotProfileService pilotProfileService, IThreatWatchlist? watchlist)
    {
        _hostileTracker = hostileTracker;
        _pilotProfileService = pilotProfileService;
        _threatWatchlist = watchlist;
        _hostileTracker.Changed += (_, _) =>
        {
            Interlocked.Increment(ref _hostileTrackerVersion);
            QueueThreatTrackerRefresh();
        };
        _hostileTracker.SightingRecorded += (_, hostile) => OnThreatSightingRecorded(hostile);
        if (watchlist is not null) watchlist.Changed += (_, _) => QueueThreatTrackerRefresh();
        ThreatTracker.ShipNameResolver = typeId => _intelFeed.GetShipTypeName(typeId);
        ThreatTracker.PreferencesChanged += async (_, _) =>
        {
            await _settingsService.SetAsync(ThreatTrackerPreferencesKey, ThreatTracker.GetPreferences());
            QueueThreatTrackerRefresh();
        };
        ThreatTracker.RowExpanded += async (_, row) => await LoadThreatRowCompanionsAsync(row);
        ThreatTracker.GroupExpanded += async (_, group) =>
        {
            // Key pilots are only shown once the fleet is open: their portraits load then.
            foreach (var row in group.KeyPilots) _ = EnsureThreatRowImagesAsync(row);
            await LoadThreatGroupStagingAsync(group);
        };
        ThreatTracker.TrailFocusChanged += (_, _) => RebuildThreatTrailForView();
        ThreatTracker.WatchlistEditorRequested += (_, _) => ThreatWatchlistEditorRequested?.Invoke(this, EventArgs.Empty);
        ThreatTracker.WatchlistRequested += async (_, request) =>
        {
            if (request.Mode is { } mode)
            {
                await AddToWatchlistAsync(request.Row.Name, request.Row.CharacterId, mode,
                    mode == ThreatWatchMode.Priority ? request.Row.Watch?.Label ?? string.Empty : string.Empty);
            }
            else
            {
                await RemoveFromWatchlistAsync(request.Row.Name);
            }
        };
    }

    private async Task InitializeThreatTrackerAsync()
    {
        ThreatIntelEnabled = await _settingsService.GetAsync<bool?>(ThreatIntelEnabledKey) ?? true;
        ThreatIntelDeepAnalysis = await _settingsService.GetAsync<bool?>(ThreatIntelDeepAnalysisKey) ?? true;
        ThreatIntelRetentionDays = await _settingsService.GetAsync<int?>(ThreatIntelRetentionDaysKey) ?? Hisa.Data.Database.ThreatIntelStore.DefaultRetentionDays;
        ShowThreatBadges = await _settingsService.GetAsync<bool?>(ShowThreatBadgesKey) ?? true;
        ThreatTrackerDockWidth = await _settingsService.GetAsync<double?>(ThreatTrackerDockWidthKey) ?? 320;
        var mode = await _settingsService.GetAsync<ThreatTrackerMode?>(ThreatTrackerModeKey) ?? ThreatTrackerMode.Docked;
        if (mode != ThreatTrackerMode.Hidden) _lastOpenThreatTrackerMode = mode;
        ThreatTrackerMode = mode;
        ThreatTracker.LoadPreferences(await _settingsService.GetAsync<ThreatTrackerPreferences>(ThreatTrackerPreferencesKey) ?? new());

        _threatTrackerTimer ??= new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread) { Interval = TimeSpan.FromSeconds(30) };
        _threatTrackerTimer.Tick -= OnThreatTrackerTimerTick;
        _threatTrackerTimer.Tick += OnThreatTrackerTimerTick;
        _threatTrackerTimer.Start();
        QueueThreatTrackerRefresh();
    }

    private void OnThreatTrackerTimerTick(object? sender, EventArgs e) => QueueThreatTrackerRefresh();

    private void QueueThreatTrackerRefresh()
    {
        if (_threatTrackerRefreshQueued) return;
        _threatTrackerRefreshQueued = true;
        Dispatcher.UIThread.Post(() =>
        {
            _threatTrackerRefreshQueued = false;
            if (IsApplicationShuttingDown) return;
            RefreshThreatTracker();
        }, DispatcherPriority.Background);
    }

    private void RefreshThreatTracker()
    {
        if (_hostileTracker is null) return;
        var now = DateTime.UtcNow;
        if (!_threatIntelEnabled)
        {
            ThreatTracker.Update([], [], new Dictionary<long, int>(), now);
            ThreatTracker.TrailFocusKey = null;
            RebuildIntelThreatForView();
            RebuildThreatTrailForView();
            ApplyThreatChips();
            return;
        }

        // Rows nobody can see catch up when the window is shown again. Alerts below never wait for that.
        _threatTrackerRowsDeferred = CanDeferThreatTrackerRows(_threatTrackerMode, _isMainWindowShown);
        if (_threatTrackerMode != ThreatTrackerMode.Hidden && !_threatTrackerRowsDeferred)
        {
            var hostiles = _hostileTracker.GetActiveHostiles(TimeSpan.FromMinutes(ThreatTracker.WindowMinutes)) ?? [];
            var jumps = ComputeJumpsFromCharacters();
            ThreatTracker.CurrentMapFilter = BuildCurrentMapFilter();
            var window = TimeSpan.FromMinutes(ThreatTracker.WindowMinutes);
            var units = (_hostileTracker.GetUnits() ?? []).Where(g => now - g.LastSighting.TimestampUtc <= window).ToList();
            ThreatTracker.Update(hostiles, units, jumps, now);
            foreach (var row in ThreatTracker.VisiblePilotRows)
            {
                _ = EnsureThreatRowImagesAsync(row);
            }

            foreach (var entry in ThreatTracker.Entries.Where(e => e.IsGroup))
            {
                _ = EnsureThreatGroupMembershipAsync(entry);
            }
        }

        RebuildIntelThreatForView();
        RebuildThreatTrailForView();
        ApplyThreatChips();
        FlushPendingThreatAlerts();
    }

    /// <summary>The docked tracker is only seen with the main window; the floating one has its own.</summary>
    internal static bool CanDeferThreatTrackerRows(ThreatTrackerMode mode, bool mainWindowShown) =>
        mode == ThreatTrackerMode.Docked && !mainWindowShown;

    /// <summary>Systems of the open map for the "Map" filter; null in universe views (everything matches).</summary>
    private Func<long, bool>? BuildCurrentMapFilter()
    {
        if (SelectedViewMode != MapViewMode.Region || CurrentGraph is not { Nodes.Count: > 0 } graph) return null;
        var ids = graph.Nodes.Select(n => n.Id).ToHashSet();
        return ids.Contains;
    }

    // Open-map filter for "On the open map" alert rules; null box = not built yet for the current view.
    private System.Runtime.CompilerServices.StrongBox<Func<long, bool>?>? _openMapAlertFilter;

    private Func<long, bool>? GetOpenMapAlertFilter() =>
        (_openMapAlertFilter ??= new(BuildCurrentMapFilter())).Value;

    /// <summary>Called when the open map changes, so the "Map" filter follows it.</summary>
    private void OnThreatMapViewChanged()
    {
        _openMapAlertFilter = null;
        if (ThreatTracker.MaxJumps == ThreatTrackerViewModel.CurrentMapJumps) QueueThreatTrackerRefresh();
    }

    /// <summary>Pushes the focused pilot/group trail and possible-location frontier to the map.</summary>
    private void RebuildThreatTrailForView()
    {
        IReadOnlyList<HostileSighting> sightings = [];
        var label = string.Empty;
        var key = ThreatTracker.TrailFocusKey;
        if (_hostileTracker is not null && _threatIntelEnabled && _threatTrackerMode != ThreatTrackerMode.Hidden && key is not null)
        {
            if (key.StartsWith("p:", StringComparison.Ordinal) && _hostileTracker.GetHostile(key[2..]) is { } hostile)
            {
                sightings = hostile.RecentSightings.OrderBy(s => s.TimestampUtc).ToList();
                label = hostile.Name;
            }
            else if ((_hostileTracker.GetUnits() ?? []).FirstOrDefault(u => u.UnitKey == key) is { } group)
            {
                sightings = group.Trail;
                label = group.Name;
            }
        }

        var trail = sightings.Count == 0 ? null : ExpandTrailAlongGates(sightings, _hostileTracker?.JumpGraph);
        if (trail is null && _threatTrail is null) return;
        if (trail is not null && _threatTrail is not null && trail.SequenceEqual(_threatTrail) && label == _threatTrailLabel) return;
        _threatTrail = trail;
        _threatTrailLabel = label;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThreatTrailForView)));
    }

    /// <summary>
    /// Sighted systems become numbered stops; the gate route between consecutive stops is filled in with pass-through
    /// points so the map draws the real path instead of a straight line across the map.
    /// </summary>
    internal static List<ThreatTrailPoint> ExpandTrailAlongGates(IReadOnlyList<HostileSighting> sightings, JumpGraph? graph)
    {
        var stops = new List<HostileSighting>();
        foreach (var s in sightings.OrderBy(s => s.TimestampUtc))
        {
            if (stops.Count > 0 && stops[^1].SystemId == s.SystemId)
            {
                stops[^1] = s;
                continue;
            }

            stops.Add(s);
        }

        var points = new List<ThreatTrailPoint>();
        for (var i = 0; i < stops.Count; i++)
        {
            if (i > 0 && graph?.Path(stops[i - 1].SystemId, stops[i].SystemId, 25) is { Count: > 2 } route)
            {
                foreach (var through in route.Skip(1).Take(route.Count - 2))
                {
                    points.Add(new ThreatTrailPoint(through, stops[i].TimestampUtc) { IsStop = false });
                }
            }

            points.Add(new ThreatTrailPoint(stops[i].SystemId, stops[i].TimestampUtc) { IsStop = true, StopNumber = i + 1 });
        }

        return points;
    }

    // ---- intel chips

    private void RegisterThreatChip(IntelOverlayHostileCard card)
    {
        lock (_threatChipCards)
        {
            if (_threatChipCards.Count > 400) _threatChipCards.RemoveAll(w => !w.TryGetTarget(out _));
            _threatChipCards.Add(new WeakReference<IntelOverlayHostileCard>(card));
        }

        if (Dispatcher.UIThread.CheckAccess()) ApplyThreatChip(card);
    }

    private IntelOverlayCard RegisterThreatHeader(IntelOverlayCard card)
    {
        lock (_threatHeaderCards)
        {
            if (_threatHeaderCards.Count > 200) _threatHeaderCards.RemoveAll(w => !w.TryGetTarget(out _));
            _threatHeaderCards.Add(new WeakReference<IntelOverlayCard>(card));
        }

        if (Dispatcher.UIThread.CheckAccess()) ApplyThreatHeader(card);
        return card;
    }

    private void ApplyThreatHeader(IntelOverlayCard card)
    {
        if (!_threatIntelEnabled || !_intelThreatByNodeId.TryGetValue(card.SolarSystemId, out var threat))
        {
            card.SetThreatAccent(null);
            return;
        }

        card.SetThreatAccent(ThreatChipBrush(threat.Level));
    }

    /// <summary>"Hot dropper · gang ~8 · camping 35m" — no names, the hostile rows below already show them.</summary>
    internal static string DescribeSystemThreat(SystemThreatSummary threat, DateTime nowUtc)
    {
        var parts = new List<string>();
        var top = ThreatClassifier.Visible(threat.Archetypes).FirstOrDefault();
        parts.Add(top == ThreatArchetype.None ? threat.Level.ToString() : ThreatClassifier.Describe(top));
        if (threat.GroupSize > 1) parts.Add($"gang ~{threat.GroupSize}");
        if (threat.Camp is { } camp) parts.Add($"camping {Math.Max(1, (int)(nowUtc - camp.SinceUtc).TotalMinutes)}m");
        return string.Join(" · ", parts);
    }

    private void ApplyThreatChips()
    {
        List<IntelOverlayCard> headerCards;
        lock (_threatHeaderCards)
        {
            _threatHeaderCards.RemoveAll(w => !w.TryGetTarget(out _));
            headerCards = _threatHeaderCards.Select(w => w.TryGetTarget(out var c) ? c : null).OfType<IntelOverlayCard>().ToList();
        }

        foreach (var card in headerCards) ApplyThreatHeader(card);

        List<IntelOverlayHostileCard> cards;
        lock (_threatChipCards)
        {
            _threatChipCards.RemoveAll(w => !w.TryGetTarget(out _));
            cards = _threatChipCards.Select(w => w.TryGetTarget(out var c) ? c : null).OfType<IntelOverlayHostileCard>().ToList();
        }

        if (cards.Count == 0) return;
        var lookup = (_hostileTracker?.GetActiveHostiles(TimeSpan.FromHours(24)) ?? [])
            .GroupBy(h => h.Name, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        foreach (var card in cards) ApplyThreatChip(card, lookup);
    }

    private void ApplyThreatChip(IntelOverlayHostileCard card, IReadOnlyDictionary<string, TrackedHostile>? lookup = null)
    {
        if (!card.IsThreatTracked || _hostileTracker is null || !_threatIntelEnabled)
        {
            card.SetThreatChip(string.Empty, null, string.Empty);
            return;
        }

        var hostile = lookup is not null
            ? lookup.GetValueOrDefault(card.Name)
            : _hostileTracker.GetHostile(card.Name);
        var watch = hostile?.Watch ?? _threatWatchlist?.Find(card.Name, card.CharacterId);
        if (watch?.Mode == ThreatWatchMode.Ignore || (hostile is null && watch is null))
        {
            card.SetThreatChip(string.Empty, null, string.Empty);
            return;
        }

        var star = watch is not null ? "★" : string.Empty;
        var watchText = watch is null ? string.Empty
            : watch.IsCorporation ? $"★ Corp on watchlist: [{watch.Ticker ?? watch.Name}]{(watch.Label.Length > 0 ? $" {watch.Label}" : string.Empty)}"
            : $"★ Watchlist{(watch.Label.Length > 0 ? $": {watch.Label}" : string.Empty)}";
        if (hostile?.Profile is not { } profile)
        {
            card.SetThreatChip($"{star}…", null, watch is null ? "Profiling…" : $"{watchText} · profiling…");
            return;
        }

        var lines = new List<string> { $"Threat {profile.Score} · {profile.Level}" };
        if (watchText.Length > 0) lines.Add(watchText);
        var tags = string.Join(", ", ThreatClassifier.Visible(profile.Archetypes).Take(3).Select(ThreatClassifier.Describe));
        if (tags.Length > 0) lines.Add(tags);
        if (hostile.CynoSuspect is { } suspect) lines.Add($"Possible cyno for {suspect.LinkedTo}");
        lines.AddRange(profile.Reasons.Where(r => r.StartsWith("  ", StringComparison.Ordinal)).Select(r => r.Trim()).Take(3));
        card.SetThreatChip($"{star}{profile.Score}", ThreatChipBrush(profile.Level), string.Join("\n", lines));
    }

    private static readonly Dictionary<ThreatLevel, Avalonia.Media.IBrush> ThreatChipBrushes = new()
    {
        [ThreatLevel.Critical] = ThemeResources.Brush("Threat.Critical"),
        [ThreatLevel.High] = ThemeResources.Brush("Threat.High"),
        [ThreatLevel.Medium] = ThemeResources.Brush("Threat.Medium"),
        [ThreatLevel.Low] = ThemeResources.Brush("Threat.Low")
    };

    private static Avalonia.Media.IBrush? ThreatChipBrush(ThreatLevel level) => ThreatChipBrushes.GetValueOrDefault(level);

    // ---- threat sighting alerts

    private void OnThreatSightingRecorded(TrackedHostile hostile)
    {
        if (!_threatIntelEnabled) return;
        // Mark the system on the map now rather than on the next 30 s tick (killmail sightings have no chat report).
        // The alert waits for that refresh, which groups the pilots sighted together into their tracker entry.
        lock (_pendingThreatAlerts)
        {
            _pendingThreatAlerts[hostile.Name] = DateTime.UtcNow;
        }

        QueueThreatTrackerRefresh();
    }

    /// <summary>
    /// Alerts on the pilots sighted since the last refresh, once per tracker entry: a pilot on their own alerts for
    /// themselves, a fleet alerts once for all its pilots. A pilot whose profile hasn't loaded yet (and who isn't on the
    /// watchlist) waits a few minutes for it, since score rules need it.
    /// </summary>
    private void FlushPendingThreatAlerts()
    {
        if (_hostileTracker is null) return;
        var ready = new List<TrackedHostile>();
        var now = DateTime.UtcNow;
        lock (_pendingThreatAlerts)
        {
            foreach (var (name, seenUtc) in _pendingThreatAlerts.ToList())
            {
                if (now - seenUtc > PendingThreatAlertWindow)
                {
                    _pendingThreatAlerts.Remove(name);
                }
                else if (_hostileTracker.GetHostile(name) is { } hostile && (hostile.Profile is not null || hostile.Watch is not null))
                {
                    _pendingThreatAlerts.Remove(name);
                    ready.Add(hostile);
                }
            }
        }

        if (ready.Count == 0) return;
        var unitByPilot = new Dictionary<string, HostileGroupView>(StringComparer.OrdinalIgnoreCase);
        foreach (var unit in _hostileTracker.GetUnits() ?? [])
        {
            foreach (var member in unit.ActiveMembers) unitByPilot.TryAdd(member.Name, unit);
        }

        var watchlist = _threatWatchlist?.Entries ?? [];
        int WatchRank(ThreatWatchEntry entry)
        {
            for (var i = 0; i < watchlist.Count; i++)
            {
                if (string.Equals(watchlist[i].Name, entry.Name, StringComparison.OrdinalIgnoreCase) && watchlist[i].Kind == entry.Kind) return i;
            }

            return int.MaxValue;
        }

        foreach (var alert in _threatAlertGate.Decide(ready, name => unitByPilot.GetValueOrDefault(name), WatchRank, now))
        {
            RaiseThreatEntryAlert(alert, unitByPilot.GetValueOrDefault(alert.Pilot.Name));
        }
    }

    private void RaiseThreatEntryAlert(EntryAlert alert, HostileGroupView? unit)
    {
        var pilot = alert.Pilot;
        var last = pilot.LastSighting;
        var watch = alert.Watch;
        var group = unit is { IsSolo: false } && alert.Size > 1 ? unit : null;
        var parts = new List<string>();
        if (watch is not null)
        {
            parts.Add(watch.IsCorporation
                ? $"[{watch.Ticker ?? watch.Name}] corp on watchlist{(watch.Label.Length > 0 ? $" ({watch.Label})" : string.Empty)}"
                : $"{pilot.Name} on watchlist{(watch.Label.Length > 0 ? $" ({watch.Label})" : string.Empty)}");
        }

        switch (alert.Reason)
        {
            case EntryAlertReason.Grew:
                parts.Add($"grew to ~{alert.Size} pilots");
                break;
            case EntryAlertReason.LevelUp:
                parts.Add($"now {alert.Level.ToString().ToLowerInvariant()} threat");
                break;
        }

        if (group is not null)
        {
            if (alert.Reason != EntryAlertReason.Grew) parts.Add($"~{alert.Size} pilots");
            var comp = string.Join(", ", group.Doctrine.Take(2)
                .Select(d => _intelFeed.GetShipTypeName(d.ShipTypeId) is { Length: > 0 } n ? $"{n} ×{d.Count}" : null)
                .OfType<string>());
            if (comp.Length > 0) parts.Add(comp);
            if (group.Detachment is { } detachment) parts.Add(detachment.Role.ToString().ToLowerInvariant() + " of a fleet");
        }
        else
        {
            if (alert.Size > 1 && alert.Reason != EntryAlertReason.Grew) parts.Add($"with ~{alert.Size} pilots");
            if (last.Source == HostileSightingSource.Killmail) parts.Add(last.IsVictim ? "died on a killmail" : "on a killmail");
            if (last.ShipTypeId is { } ship && _intelFeed.GetShipTypeName(ship) is { Length: > 0 } shipName) parts.Add(shipName);
            if (pilot.CynoSuspect is { } suspect) parts.Add($"possible cyno for {suspect.LinkedTo}");
            if (pilot.Profile is { } profile)
            {
                var tags = string.Join(", ", ThreatClassifier.Visible(profile.Archetypes).Take(2).Select(ThreatClassifier.Describe));
                if (tags.Length > 0) parts.Add(tags);
            }
        }

        var summary = parts.Count == 0 ? $"Seen in {last.SystemName}" : string.Join(" · ", parts);
        // One event per alert: the watchlist rule when it's about a watchlist match, the score rules otherwise.
        var eventType = watch is not null ? AlertEventType.ThreatSighting : AlertEventType.ThreatScore;
        if (eventType == AlertEventType.ThreatScore && alert.Score <= 0) return;
        EvaluateAlertRules(new AlertSourceEvent
        {
            EventType = eventType,
            TimestampUtc = last.TimestampUtc,
            SolarSystemId = last.SystemId,
            RegionId = ResolveRegionId(last.SystemId),
            DedupeKey = $"threat-entry:{alert.Key}:{alert.Sequence}",
            Summary = summary,
            SystemName = last.SystemName,
            ThreatPilotName = group?.Name ?? pilot.Name,
            ThreatCharacterId = pilot.CharacterId,
            ThreatScore = alert.Score,
            ThreatLevel = alert.Level,
            ThreatWatchlisted = watch is not null,
            ThreatLabel = watch?.Label
        });
    }

    /// <summary>
    /// Adds a "Watchlist pilot seen" rule once, then (once) splits old mixed watchlist/score rules into
    /// separate watchlist and score rules scoped to the open map, seeding a score rule if none exists.
    /// </summary>
    private async Task SeedThreatAlertRuleAsync()
    {
        if (await _settingsService.GetAsync<bool?>(ThreatAlertSeededKey) != true)
        {
            if (_alertRules.All(r => r.EventType != AlertEventType.ThreatSighting))
            {
                var rules = _alertRules.ToList();
                rules.Add(new AlertRule
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Name = "Watchlist pilot seen",
                    Enabled = true,
                    EventType = AlertEventType.ThreatSighting,
                    ScopeMode = AlertLocationScopeMode.OpenMap,
                    CooldownSeconds = 60,
                    Actions = [AlertActionType.ShowPopup, AlertActionType.PlaySound]
                });
                _alertRules = rules;
                await _settingsService.SetAsync(AlertRulesKey, rules);
            }

            await _settingsService.SetAsync(ThreatAlertSeededKey, true);
        }

        if (await _settingsService.GetAsync<bool?>(ThreatAlertSplitKey) != true)
        {
            var rules = Hisa.Services.Alerts.ThreatAlertRuleMigration.Migrate(_alertRules);
            _alertRules = rules;
            await _settingsService.SetAsync(AlertRulesKey, rules);
            await _settingsService.SetAsync(ThreatAlertSplitKey, true);
        }
    }

    // ---- watchlist editing

    public IReadOnlyList<ThreatWatchEntry> GetWatchlistSnapshot() =>
        (_threatWatchlist?.Entries ?? []).Select(e => new ThreatWatchEntry
        {
            Name = e.Name, Kind = e.Kind, CharacterId = e.CharacterId, CorporationId = e.CorporationId, Ticker = e.Ticker,
            Label = e.Label, Note = e.Note, Mode = e.Mode
        }).ToList();

    public async Task SaveWatchlistAsync(IReadOnlyList<ThreatWatchEntry> entries)
    {
        if (_threatWatchlist is null) return;
        await _threatWatchlist.SaveAsync(entries);
        QueueThreatTrackerRefresh();
    }

    public async Task AddToWatchlistAsync(string name, long? characterId, ThreatWatchMode mode, string label = "")
    {
        if (_threatWatchlist is null || string.IsNullOrWhiteSpace(name)) return;
        var entries = GetWatchlistSnapshot().Where(e => e.IsCorporation || !string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
        entries.Add(new ThreatWatchEntry { Name = name.Trim(), CharacterId = characterId, Mode = mode, Label = label });
        await SaveWatchlistAsync(entries);
    }

    public async Task RemoveFromWatchlistAsync(string name)
    {
        if (_threatWatchlist is null) return;
        await SaveWatchlistAsync(GetWatchlistSnapshot().Where(e => e.IsCorporation || !string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase)).ToList());
    }

    /// <summary>
    /// Max pilot threat per system. Systems with chat intel get it folded into their report; systems where a scored
    /// hostile was last seen some other way (a killmail, usually) are added to the map's intel scores too, so they get
    /// the same ring, node colour and hover as a chat report.
    /// </summary>
    private void RebuildIntelThreatForView()
    {
        var result = new Dictionary<long, SystemThreatSummary>();
        var pilotScores = new Dictionary<long, Dictionary<string, (int Score, ThreatLevel Level)>>();
        var threatOnlyCounts = new Dictionary<long, HashSet<string>>();
        var liveIntel = _intelHostileScoresByNodeId;
        if (_hostileTracker is not null && _threatIntelEnabled)
        {
            var mapNodeIds = ThreatMapNodeIds();
            var clearedAfter = ClearedIntelSystems();
            var window = TimeSpan.FromMinutes(Math.Max(1, IntelSystemExpiryMinutes));
            var (activeHostiles, groups) = ThreatOverlayInputs(window);
            foreach (var hostile in activeHostiles)
            {
                if (hostile.Profile is not { } profile || profile.Score <= 0) continue;
                var systemId = hostile.LastSighting.SystemId;
                if (!liveIntel.TryGetValue(systemId, out var hostileScore) || hostileScore <= 0)
                {
                    // No chat intel here: mark it from the threat itself, unless the system is off the open map
                    // or someone called it clear after this sighting.
                    if (mapNodeIds is null || !mapNodeIds.Contains(systemId)) continue;
                    if (clearedAfter.TryGetValue(systemId, out var clearedUtc) && clearedUtc >= hostile.LastSighting.TimestampUtc) continue;
                    if (!threatOnlyCounts.TryGetValue(systemId, out var names))
                        threatOnlyCounts[systemId] = names = new(StringComparer.OrdinalIgnoreCase);
                    names.Add(hostile.Name);
                }
                var group = groups.TryGetValue(hostile.Name, out var g) && g.LastSighting.SystemId == systemId ? g : null;
                var useGroup = group is not null && group.MaxScore > profile.Score;
                var score = useGroup ? group!.MaxScore : profile.Score;
                var level = useGroup ? group!.Level : profile.Level;
                var camp = group?.Camp ?? hostile.Camp;
                if (!pilotScores.TryGetValue(systemId, out var scores))
                    pilotScores[systemId] = scores = new(StringComparer.OrdinalIgnoreCase);
                scores[hostile.Name] = (profile.Score, profile.Level);
                if (result.TryGetValue(systemId, out var existing) && existing.Score >= score)
                {
                    result[systemId] = existing with
                    {
                        Archetypes = existing.Archetypes | profile.Archetypes,
                        Camp = existing.Camp ?? camp
                    };
                    continue;
                }

                result[systemId] = new SystemThreatSummary(score, level,
                    profile.Archetypes | (existing?.Archetypes ?? ThreatArchetype.None), hostile.Name)
                {
                    GroupName = group?.Name,
                    GroupSize = group?.ActiveSize ?? hostile.ObservedGroupSize,
                    Camp = camp ?? existing?.Camp
                };
            }
        }

        var now = DateTime.UtcNow;
        foreach (var (systemId, summary) in result.ToList())
        {
            var text = DescribeSystemThreat(summary, now);
            result[systemId] = summary with
            {
                PilotScores = pilotScores.TryGetValue(systemId, out var scores) ? scores : summary.PilotScores,
                Description = text.StartsWith(summary.Level.ToString(), StringComparison.Ordinal) ? text : $"{summary.Level} · {text}"
            };
        }

        // Threat-only systems join the chat intel scores the map draws rings and colours from. The count is the
        // pilots we know of there (or the gang size, when the killmail showed a bigger one).
        Dictionary<long, int>? merged = null;
        foreach (var (systemId, names) in threatOnlyCounts)
        {
            merged ??= new Dictionary<long, int>(liveIntel);
            var size = result.TryGetValue(systemId, out var summary) ? summary.GroupSize : 1;
            merged[systemId] = Math.Max(names.Count, Math.Max(1, size));
        }

        var scoresForView = (IReadOnlyDictionary<long, int>?)merged ?? liveIntel;
        var scoresChanged = !SameScores(scoresForView, _intelHostileScoresWithThreatsForView);
        if (scoresChanged)
        {
            _intelHostileScoresWithThreatsForView = scoresForView;
        }

        // Badges are baked into the map's static picture: only hand over a change.
        if (!SameThreats(result, _intelThreatByNodeId))
        {
            _intelThreatByNodeId = result;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IntelThreatByNodeIdForView)));
        }

        if (scoresChanged)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IntelHostileScoresByNodeIdForView)));
        }

        static bool SameScores(IReadOnlyDictionary<long, int> a, IReadOnlyDictionary<long, int> b) =>
            ReferenceEquals(a, b) || a.Count == b.Count && a.All(kvp => b.TryGetValue(kvp.Key, out var v) && v == kvp.Value);
    }

    private int _hostileTrackerVersion;
    private (int Version, TimeSpan Window, DateTime AtUtc, IReadOnlyList<TrackedHostile> Hostiles, Dictionary<string, HostileGroupView> Groups)? _threatOverlayInputs;
    /// <summary>Scores and ages move on even without news: re-read at least this often.</summary>
    private static readonly TimeSpan ThreatOverlayInputsLifetime = TimeSpan.FromSeconds(30);

    /// <summary>
    /// The tracker's active hostiles (fully scored) and groups. Building them is the expensive part of the threat
    /// overlay, so the last answer is reused until the tracker reports a change.
    /// </summary>
    private (IReadOnlyList<TrackedHostile> Hostiles, Dictionary<string, HostileGroupView> Groups) ThreatOverlayInputs(TimeSpan window)
    {
        var version = Volatile.Read(ref _hostileTrackerVersion);
        var now = DateTime.UtcNow;
        if (_threatOverlayInputs is { } cached && cached.Version == version && cached.Window == window
            && now - cached.AtUtc < ThreatOverlayInputsLifetime)
        {
            return (cached.Hostiles, cached.Groups);
        }

        // Each pilot's entry in the tracker (a fleet, a detached part of one, or a crew), by pilot name.
        var groups = new Dictionary<string, HostileGroupView>(StringComparer.OrdinalIgnoreCase);
        foreach (var unit in (_hostileTracker!.GetUnits() ?? []).Where(u => !u.IsSolo))
            foreach (var member in unit.ActiveMembers)
                groups.TryAdd(member.Name, unit);
        var hostiles = _hostileTracker.GetActiveHostiles(window) ?? [];
        _threatOverlayInputs = (version, window, now, hostiles, groups);
        return (hostiles, groups);
    }

    /// <summary>Systems of the open map, or null when no system map is open (region overview).</summary>
    private HashSet<long>? ThreatMapNodeIds()
    {
        var graph = CurrentGraph;
        if (graph is null || graph.Nodes.Count == 0 || SelectedViewMode == MapViewMode.UniverseRegions) return null;
        return graph.Nodes.Select(n => n.Id).ToHashSet();
    }

    /// <summary>When each system was last reported clear in chat intel.</summary>
    private Dictionary<long, DateTime> ClearedIntelSystems()
    {
        lock (_intelSnapshotsBySystemId)
        {
            return _intelSnapshotsBySystemId
                .Where(kvp => kvp.Value.IsClear)
                .ToDictionary(kvp => kvp.Key, kvp => kvp.Value.LastUpdatedUtc);
        }
    }

    private IReadOnlyDictionary<long, int> ComputeJumpsFromCharacters()
    {
        var graph = _systemJumpGraph;
        if (graph is null) return new Dictionary<long, int>();
        var origins = new List<long>();
        lock (_localCharacterLocationsByCharacterId)
        {
            foreach (var location in _localCharacterLocationsByCharacterId.Values)
            {
                var id = ResolveSystemIdByName(location.SolarSystemName);
                if (id > 0) origins.Add(id);
            }
        }

        if (origins.Count == 0) return new Dictionary<long, int>();
        if (_jumpAdjacency is not { } cached || !ReferenceEquals(cached.Graph, graph))
        {
            var adjacency = new Dictionary<long, List<long>>();
            foreach (var link in graph.Links)
            {
                (adjacency.TryGetValue(link.FromId, out var a) ? a : adjacency[link.FromId] = []).Add(link.ToId);
                (adjacency.TryGetValue(link.ToId, out var b) ? b : adjacency[link.ToId] = []).Add(link.FromId);
            }

            _jumpAdjacency = cached = (graph, adjacency);
        }

        return BreadthFirstJumps(cached.Adjacency, origins, MaxJumpSearchDepth);
    }

    internal static Dictionary<long, int> BreadthFirstJumps(IReadOnlyDictionary<long, List<long>> adjacency, IEnumerable<long> origins, int maxDepth)
    {
        var distances = new Dictionary<long, int>();
        var queue = new Queue<long>();
        foreach (var origin in origins)
        {
            if (distances.TryAdd(origin, 0)) queue.Enqueue(origin);
        }

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var depth = distances[current];
            if (depth >= maxDepth || !adjacency.TryGetValue(current, out var neighbours)) continue;
            foreach (var next in neighbours)
            {
                if (distances.TryAdd(next, depth + 1)) queue.Enqueue(next);
            }
        }

        return distances;
    }

    private async Task EnsureThreatRowImagesAsync(ThreatTrackerRow row)
    {
        try
        {
            if (row.CharacterId is not { } characterId || characterId > int.MaxValue) return;
            if (row.Portrait is null)
            {
                row.Portrait = await GetOrLoadCachedBitmapAsync(
                    IntelPortraitBitmapCache,
                    (int)characterId,
                    "characters",
                    $"{characterId}.png",
                    $"https://images.evetech.net/characters/{characterId}/portrait?tenant=tranquility&size=64",
                    checkServerForNewer: false);
            }

            if (string.IsNullOrEmpty(row.Membership) && row.Profile is { CorporationId: > 0 and <= int.MaxValue } profile)
            {
                var corp = await GetOrLoadCorporationTickerAsync((int)profile.CorporationId);
                var alliance = profile.AllianceId is { } allianceId and > 0 and <= int.MaxValue
                    ? await GetOrLoadAllianceTickerAsync((int)allianceId)
                    : string.Empty;
                var parts = new[] { corp, alliance }.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => $"[{t}]");
                row.Membership = string.Join(" ", parts);
            }
        }
        catch (Exception)
        {
            // Images and tickers are decoration; the row works without them.
        }
    }

    private async Task LoadThreatRowCompanionsAsync(ThreatTrackerRow row)
    {
        if (_hostileTracker is null || row.CharacterId is not { } characterId) return;
        try
        {
            row.Companions = await _hostileTracker.GetCompanionsAsync(characterId, 12);
        }
        catch (Exception)
        {
            row.Companions = [];
        }

        try
        {
            row.StagingText = DescribeStaging(await _hostileTracker.GetLongTermMovementAsync([characterId]));
        }
        catch (Exception)
        {
            row.StagingText = string.Empty;
        }
    }

    private async Task LoadThreatGroupStagingAsync(ThreatTrackerEntry row)
    {
        if (_hostileTracker is null || row.Group is not { } group) return;
        try
        {
            var ids = group.AllMembers.Select(m => m.CharacterId).ToList();
            row.StagingText = DescribeStaging(await _hostileTracker.GetLongTermMovementAsync(ids));
        }
        catch (Exception)
        {
            row.StagingText = string.Empty;
        }
    }

    internal static string DescribeStaging(MovementSummary? movement) =>
        movement is null || movement.FrequentSystems.Count == 0
            ? string.Empty
            : string.Join(", ", movement.FrequentSystems.Select(f => $"{f.SystemName} ({f.Days} days)"));

    private async Task EnsureThreatGroupMembershipAsync(ThreatTrackerEntry row)
    {
        try
        {
            if (!string.IsNullOrEmpty(row.Membership) || row.Group is not { } group) return;
            var alliance = group.DominantAllianceId is { } allianceId and > 0 and <= int.MaxValue
                ? await GetOrLoadAllianceTickerAsync((int)allianceId)
                : string.Empty;
            var corp = string.IsNullOrWhiteSpace(alliance) && group.DominantCorporationId is { } corpId and > 0 and <= int.MaxValue
                ? await GetOrLoadCorporationTickerAsync((int)corpId)
                : string.Empty;
            var ticker = string.IsNullOrWhiteSpace(alliance) ? corp : alliance;
            row.Membership = string.IsNullOrWhiteSpace(ticker) ? string.Empty : $"[{ticker}]";
        }
        catch (Exception)
        {
            // Tickers are decoration.
        }
    }
}
