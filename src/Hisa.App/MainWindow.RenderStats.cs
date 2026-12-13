using Avalonia.Threading;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hisa.App;

public partial class MainWindow
{
    private static readonly TimeSpan RenderStatsInterval = TimeSpan.FromMinutes(5);
    private DispatcherTimer? _renderStatsTimer;
    private long _lastLoggedMapBakes;
    private int _lastLoggedOverlayRebuilds;

    /// <summary>
    /// Every few minutes, writes how often the intel overlays were rebuilt and the map re-baked its picture to the
    /// log (Debug window), so busy nights can be compared. Silent when nothing happened.
    /// </summary>
    private void StartRenderStatsLog()
    {
        var logger = _services?.GetService<ILoggerFactory>()?.CreateLogger("Hisa.App.MapActivity");
        if (logger is null || _renderStatsTimer is not null) return;
        _renderStatsTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = RenderStatsInterval };
        _renderStatsTimer.Tick += (_, _) =>
        {
            if (_boundVm is null) return;
            var bakes = MainMapControl.StaticLayerBakeCount;
            var rebuilds = _boundVm.IntelPresenceRebuildCount;
            if (bakes == _lastLoggedMapBakes && rebuilds == _lastLoggedOverlayRebuilds) return;
            logger.LogInformation(
                "Map activity, last {Minutes} min: {Rebuilds} intel overlay rebuilds, {Bakes} map redraws.",
                (int)RenderStatsInterval.TotalMinutes, rebuilds - _lastLoggedOverlayRebuilds, bakes - _lastLoggedMapBakes);
            _lastLoggedMapBakes = bakes;
            _lastLoggedOverlayRebuilds = rebuilds;
        };
        _renderStatsTimer.Start();
    }
}
