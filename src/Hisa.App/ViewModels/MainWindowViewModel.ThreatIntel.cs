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
    private int _threatIntelRetentionDays = 30;
    private bool _showThreatBadges = true;
    private ThreatTrackerMode _threatTrackerMode = ThreatTrackerMode.Docked;
    private double _threatTrackerDockWidth = 320;
    private bool _threatTrackerRefreshQueued;
    private (MapGraph Graph, Dictionary<long, List<long>> Adjacency)? _jumpAdjacency;

    public ThreatTrackerViewModel ThreatTracker { get; } = new();

    public IReadOnlyDictionary<long, SystemThreatSummary> IntelThreatByNodeIdForView => _intelThreatByNodeId;

    private IReadOnlyList<ThreatTrailPoint>? _threatTrail;
    private IReadOnlyDictionary<long, double>? _threatPossibleLocations;

    /// <summary>Trail of the pilot or group focused in the Threat Tracker, oldest first.</summary>
    public IReadOnlyList<ThreatTrailPoint>? ThreatTrailForView => _threatTrail;

    /// <summary>Where the focused pilot or group could be now, with a 0–1 confidence per system.</summary>
    public IReadOnlyDictionary<long, double>? ThreatPossibleLocationsForView => _threatPossibleLocations;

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
            SetProperty(ref _threatTrackerDockWidth, Math.Clamp(value, 240, 640));
        }
    }

    /// <summary>Saves the docked width; called once a resize drag ends rather than on every pointer move.</summary>
    public void PersistThreatTrackerDockWidth() => _ = _settingsService.SetAsync(ThreatTrackerDockWidthKey, _threatTrackerDockWidth);

    public void DockThreatTracker() => ThreatTrackerMode = _lastOpenThreatTrackerMode = ThreatTrackerMode.Docked;
    public void PopOutThreatTracker() => ThreatTrackerMode = _lastOpenThreatTrackerMode = ThreatTrackerMode.Floating;
    public void HideThreatTracker() => ThreatTrackerMode = ThreatTrackerMode.Hidden;

    public Task<WindowPlacementState?> GetThreatTrackerPlacementAsync() => _settingsService.GetAsync<WindowPlacementState>(ThreatTrackerPlacementKey);
    public Task SaveThreatTrackerPlacementAsync(WindowPlacementState placement) => _settingsService.SetAsync(ThreatTrackerPlacementKey, placement);

    private void AttachThreatIntel(IHostileTracker hostileTracker, IPilotProfileService pilotProfileService)
    {
        _hostileTracker = hostileTracker;
        _pilotProfileService = pilotProfileService;
        _hostileTracker.Changed += (_, _) => QueueThreatTrackerRefresh();
        ThreatTracker.ShipNameResolver = typeId => _intelFeed.GetShipTypeName(typeId);
        ThreatTracker.PreferencesChanged += async (_, _) =>
        {
            await _settingsService.SetAsync(ThreatTrackerPreferencesKey, ThreatTracker.GetPreferences());
            QueueThreatTrackerRefresh();
        };
        ThreatTracker.RowExpanded += async (_, row) => await LoadThreatRowCompanionsAsync(row);
        ThreatTracker.GroupExpanded += async (_, group) => await LoadThreatGroupStagingAsync(group);
        ThreatTracker.TrailFocusChanged += (_, _) => RebuildThreatTrailForView();
    }

    private async Task InitializeThreatTrackerAsync()
    {
        ThreatIntelEnabled = await _settingsService.GetAsync<bool?>(ThreatIntelEnabledKey) ?? true;
        ThreatIntelDeepAnalysis = await _settingsService.GetAsync<bool?>(ThreatIntelDeepAnalysisKey) ?? true;
        ThreatIntelRetentionDays = await _settingsService.GetAsync<int?>(ThreatIntelRetentionDaysKey) ?? 30;
        ShowThreatBadges = await _settingsService.GetAsync<bool?>(ShowThreatBadgesKey) ?? true;
        ThreatTrackerDockWidth = await _settingsService.GetAsync<double?>(ThreatTrackerDockWidthKey) ?? 320;
        var mode = await _settingsService.GetAsync<ThreatTrackerMode?>(ThreatTrackerModeKey) ?? ThreatTrackerMode.Docked;
        if (mode != ThreatTrackerMode.Hidden) _lastOpenThreatTrackerMode = mode;
        ThreatTrackerMode = mode;
        ThreatTracker.LoadPreferences(await _settingsService.GetAsync<ThreatTrackerPreferences>(ThreatTrackerPreferencesKey) ?? new());

        _threatTrackerTimer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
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
            ThreatTracker.Update([], new Dictionary<long, int>(), now);
            ThreatTracker.UpdateGroups([], new Dictionary<long, int>(), now);
            ThreatTracker.TrailFocusKey = null;
            RebuildIntelThreatForView();
            RebuildThreatTrailForView();
            return;
        }

        if (_threatTrackerMode != ThreatTrackerMode.Hidden)
        {
            var hostiles = _hostileTracker.GetActiveHostiles(TimeSpan.FromMinutes(ThreatTracker.WindowMinutes)) ?? [];
            var jumps = ComputeJumpsFromCharacters();
            ThreatTracker.Update(hostiles, jumps, now);
            foreach (var row in ThreatTracker.Rows)
            {
                _ = EnsureThreatRowImagesAsync(row);
            }

            var window = TimeSpan.FromMinutes(ThreatTracker.WindowMinutes);
            var groups = (_hostileTracker.GetGroups() ?? []).Where(g => now - g.LastSighting.TimestampUtc <= window).ToList();
            ThreatTracker.UpdateGroups(groups, jumps, now);
            foreach (var group in ThreatTracker.Groups)
            {
                _ = EnsureThreatGroupMembershipAsync(group);
            }
        }

        RebuildIntelThreatForView();
        RebuildThreatTrailForView();
    }

    /// <summary>Pushes the focused pilot/group trail and possible-location frontier to the map.</summary>
    private void RebuildThreatTrailForView()
    {
        IReadOnlyList<HostileSighting> sightings = [];
        MovementSummary? movement = null;
        var key = ThreatTracker.TrailFocusKey;
        if (_hostileTracker is not null && _threatIntelEnabled && _threatTrackerMode != ThreatTrackerMode.Hidden && key is not null)
        {
            if (key.StartsWith("p:", StringComparison.Ordinal) && _hostileTracker.GetHostile(key[2..]) is { } hostile)
            {
                sightings = hostile.RecentSightings.OrderBy(s => s.TimestampUtc).ToList();
                movement = hostile.Movement;
            }
            else if (key.StartsWith("g:", StringComparison.Ordinal) && long.TryParse(key[2..], out var groupKey) &&
                     (_hostileTracker.GetGroups() ?? []).FirstOrDefault(g => g.Key == groupKey) is { } group)
            {
                sightings = group.Trail;
                movement = group.Movement;
            }
        }

        var trail = sightings.Count == 0 ? null : sightings.Select(s => new ThreatTrailPoint(s.SystemId, s.TimestampUtc)).ToList();
        var graph = _hostileTracker?.JumpGraph;
        var possible = movement is null || graph is null
            ? null
            : MovementAnalysis.PossibleLocations(movement, graph, DateTime.UtcNow);
        if (possible is { Count: 0 }) possible = null;
        if (trail is null && possible is null && _threatTrail is null && _threatPossibleLocations is null) return;
        _threatTrail = trail;
        _threatPossibleLocations = possible;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThreatTrailForView)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThreatPossibleLocationsForView)));
    }

    /// <summary>Max pilot threat per system that currently shows intel on the map.</summary>
    private void RebuildIntelThreatForView()
    {
        var result = new Dictionary<long, SystemThreatSummary>();
        if (_hostileTracker is not null && _threatIntelEnabled)
        {
            var liveIntel = _intelHostileScoresByNodeId;
            var window = TimeSpan.FromMinutes(Math.Max(1, IntelSystemExpiryMinutes));
            foreach (var hostile in _hostileTracker.GetActiveHostiles(window) ?? [])
            {
                if (hostile.Profile is not { } profile || profile.Score <= 0) continue;
                var systemId = hostile.LastSighting.SystemId;
                if (!liveIntel.TryGetValue(systemId, out var hostileScore) || hostileScore <= 0) continue;
                if (result.TryGetValue(systemId, out var existing) && existing.Score >= profile.Score)
                {
                    result[systemId] = existing with { Archetypes = existing.Archetypes | profile.Archetypes };
                    continue;
                }

                result[systemId] = new SystemThreatSummary(profile.Score, profile.Level,
                    profile.Archetypes | (existing?.Archetypes ?? ThreatArchetype.None), hostile.Name);
            }
        }

        if (result.Count == 0 && _intelThreatByNodeId.Count == 0) return;
        _intelThreatByNodeId = result;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IntelThreatByNodeIdForView)));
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

    private async Task LoadThreatGroupStagingAsync(ThreatTrackerGroupRow row)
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

    private async Task EnsureThreatGroupMembershipAsync(ThreatTrackerGroupRow row)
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
