using System.ComponentModel;
using Avalonia.Threading;
using Hisa.Core;
using Hisa.Core.Models;
using Hisa.Rendering;

namespace Hisa.App;

/// <summary>
/// When the intel overlays are rebuilt. A burst of reports (zKill, portraits and logos arriving, the intel feed's
/// snapshot) becomes one rebuild a moment later; kills off the open map don't rebuild at all; nothing is rebuilt
/// while the window is minimized or hidden (it catches up when shown); and rings expire on time even when no new
/// report arrives.
/// </summary>
public partial class MainWindowViewModel
{
    internal static readonly TimeSpan IntelPresenceBatchDelay = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan MinIntelPresenceExpiryDelay = TimeSpan.FromSeconds(5);
    private bool _intelPresenceRebuildQueued;
    private bool _intelPresenceRebuildDeferred;
    private bool _intelPresencePopupsPending;
    private bool _intelPresenceHoverDetailsChanged;
    private DispatcherTimer? _intelPresenceExpiryTimer;
    private MapGraph? _openMapGraph;
    private IReadOnlySet<long>? _openMapNodeIds;
    private IReadOnlySet<string>? _openMapSystemNames;
    // Killmail hover cards don't depend on anything else on the map: built once per report, rebuilt when a
    // portrait, ticker or name for them arrives (or on any full rebuild).
    private readonly Dictionary<string, IntelMapHoverKillmail> _zkillHoverCardCache = new(StringComparer.Ordinal);

    /// <summary>Overlay rebuilds since start, for the Debug window.</summary>
    internal int IntelPresenceRebuildCount { get; private set; }

    /// <summary>Rebuilds the intel overlays shortly, folding everything else that asks in the meantime into one pass.</summary>
    private void QueueIntelPresenceRebuild(bool popupsChanged = false, bool hoverDetailsChanged = false)
    {
        // DispatcherTimer.RunOnce binds to the calling thread's dispatcher (Avalonia 12), so hop to the UI thread first.
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => QueueIntelPresenceRebuild(popupsChanged, hoverDetailsChanged));
            return;
        }

        _intelPresencePopupsPending |= popupsChanged;
        _intelPresenceHoverDetailsChanged |= hoverDetailsChanged;
        if (_intelPresenceRebuildQueued) return;
        _intelPresenceRebuildQueued = true;
        DispatcherTimer.RunOnce(RunQueuedIntelPresenceRebuild, IntelPresenceBatchDelay, DispatcherPriority.Background);
    }

    private void RunQueuedIntelPresenceRebuild()
    {
        _intelPresenceRebuildQueued = false;
        if (IsApplicationShuttingDown) return;
        if (!_isMainWindowShown)
        {
            // Nothing is on screen: catch up once the window is shown again. Popups are still handed over so their
            // timing doesn't change.
            _intelPresenceRebuildDeferred = true;
            RaisePendingReportPopups();
            return;
        }

        RebuildQueuedIntelPresence();
    }

    private void RunDeferredIntelPresenceRebuild()
    {
        if (!_intelPresenceRebuildDeferred || _intelPresenceRebuildQueued) return;
        _intelPresenceRebuildDeferred = false;
        RebuildQueuedIntelPresence();
    }

    private void RebuildQueuedIntelPresence()
    {
        if (_intelPresenceHoverDetailsChanged) _zkillHoverCardCache.Clear();
        _intelPresenceHoverDetailsChanged = false;
        RebuildIntelPresenceCore();
        RaisePendingReportPopups();
    }

    private void RaisePendingReportPopups()
    {
        if (!_intelPresencePopupsPending) return;
        _intelPresencePopupsPending = false;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(MapReportPopupRequests)));
    }

    private void UpdateOpenMapNodes(MapGraph? graph)
    {
        if (ReferenceEquals(graph, _openMapGraph) && _openMapNodeIds is not null) return;
        _openMapGraph = graph;
        if (graph is null || graph.Nodes.Count == 0 || SelectedViewMode == MapViewMode.UniverseRegions)
        {
            Volatile.Write(ref _openMapNodeIds, null);
            Volatile.Write(ref _openMapSystemNames, null);
            _openMapGraph = null;
            return;
        }

        Volatile.Write(ref _openMapNodeIds, graph.Nodes.Select(n => n.Id).ToHashSet());
        Volatile.Write(ref _openMapSystemNames, graph.Nodes.Where(n => !string.IsNullOrWhiteSpace(n.Name))
            .Select(n => n.Name!).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>True when one of the report's systems is on the open map (the region overview has none).</summary>
    private bool IsReportOnOpenMap(IntelChatReport report)
    {
        UpdateOpenMapNodes(CurrentGraph);
        var names = Volatile.Read(ref _openMapSystemNames);
        return names is not null && report.Systems.Any(system => !string.IsNullOrWhiteSpace(system) && names.Contains(system));
    }

    /// <summary>
    /// Whether a new intel snapshot changes anything the overlays show: a system on the open map changed, or one
    /// anywhere that names hostile pilots (they may have moved off a system on the map).
    /// </summary>
    internal static bool IntelSnapshotChangeMatters(
        IReadOnlyDictionary<long, IntelSystemSnapshot> before,
        IReadOnlyDictionary<long, IntelSystemSnapshot> after,
        IReadOnlySet<long>? mapNodeIds)
    {
        if (mapNodeIds is null) return false;
        foreach (var (id, snapshot) in after)
        {
            if (before.TryGetValue(id, out var old) && ReferenceEquals(old, snapshot)) continue;
            if (mapNodeIds.Contains(id) || snapshot.HostilePilotNames.Any() || old?.HostilePilotNames.Any() == true) return true;
        }

        foreach (var (id, old) in before)
        {
            if (!after.ContainsKey(id) && (mapNodeIds.Contains(id) || old.HostilePilotNames.Any())) return true;
        }

        return false;
    }

    private IntelMapHoverKillmail CachedZkillHoverCard(IntelChatReport report, Func<IntelMapHoverKillmail> build)
    {
        if (string.IsNullOrEmpty(report.DedupeKey)) return build();
        if (_zkillHoverCardCache.TryGetValue(report.DedupeKey, out var card)) return card;
        return _zkillHoverCardCache[report.DedupeKey] = build();
    }

    /// <summary>Keeps only the cards still shown, so the cache never outgrows the report history.</summary>
    private void TrimZkillHoverCardCache(IReadOnlyDictionary<long, IReadOnlyList<IntelMapHoverKillmail>> shown)
    {
        if (_zkillHoverCardCache.Count == 0) return;
        var keep = new HashSet<string>(shown.Values.SelectMany(list => list).Select(card => card.ReportId), StringComparer.Ordinal);
        foreach (var key in _zkillHoverCardCache.Keys.Where(key => !keep.Contains(key)).ToList())
        {
            _zkillHoverCardCache.Remove(key);
        }
    }

    /// <summary>Rebuilds again when the next ring or report on the open map is due to expire.</summary>
    private void ScheduleIntelPresenceExpiry(IEnumerable<DateTime> expiriesUtc)
    {
        var next = DateTime.MaxValue;
        foreach (var at in expiriesUtc)
        {
            if (at < next) next = at;
        }

        if (next == DateTime.MaxValue) return;
        var delay = next - DateTime.UtcNow + TimeSpan.FromMilliseconds(250);
        if (delay < MinIntelPresenceExpiryDelay) delay = MinIntelPresenceExpiryDelay;
        if (_intelPresenceExpiryTimer is null)
        {
            _intelPresenceExpiryTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher.UIThread);
            _intelPresenceExpiryTimer.Tick += (_, _) =>
            {
                _intelPresenceExpiryTimer.Stop();
                QueueIntelPresenceRebuild();
            };
        }

        _intelPresenceExpiryTimer.Stop();
        _intelPresenceExpiryTimer.Interval = delay;
        _intelPresenceExpiryTimer.Start();
    }

    internal static bool SameIconKeys(
        IReadOnlyDictionary<long, IReadOnlyList<string>> a, IReadOnlyDictionary<long, IReadOnlyList<string>> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        foreach (var (id, keys) in a)
        {
            if (!b.TryGetValue(id, out var other) || !keys.SequenceEqual(other, StringComparer.Ordinal)) return false;
        }

        return true;
    }

    internal static bool SameThreats(
        IReadOnlyDictionary<long, SystemThreatSummary> a, IReadOnlyDictionary<long, SystemThreatSummary> b)
    {
        if (ReferenceEquals(a, b)) return true;
        if (a.Count != b.Count) return false;
        foreach (var (id, x) in a)
        {
            if (!b.TryGetValue(id, out var y)) return false;
            if (x.Score != y.Score || x.Level != y.Level || x.Archetypes != y.Archetypes ||
                !string.Equals(x.TopPilotName, y.TopPilotName, StringComparison.Ordinal) ||
                !string.Equals(x.GroupName, y.GroupName, StringComparison.Ordinal) || x.GroupSize != y.GroupSize ||
                !string.Equals(x.Description, y.Description, StringComparison.Ordinal) || !Equals(x.Camp, y.Camp) ||
                x.PilotScores.Count != y.PilotScores.Count ||
                x.PilotScores.Any(kvp => !y.PilotScores.TryGetValue(kvp.Key, out var v) || v != kvp.Value))
            {
                return false;
            }
        }

        return true;
    }
}
