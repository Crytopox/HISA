using System.Runtime;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Hisa.App;

public partial class MainWindow
{
    // Long enough that a quick minimize/restore or a trip to the tray and back keeps the map's caches.
    private static readonly TimeSpan HiddenTrimDelay = TimeSpan.FromSeconds(30);
    private DispatcherTimer? _hiddenTrimTimer;
    private bool _hiddenResourcesReleased;

    /// <summary>
    /// Runs on every minimize, hide-to-tray and restore. After the window has stayed out of sight for
    /// <see cref="HiddenTrimDelay"/>, the map's bitmaps and label caches are freed and memory is handed back.
    /// </summary>
    private void UpdateHiddenMemoryTrim()
    {
        var hidden = !IsVisible || WindowState == WindowState.Minimized;
        if (!hidden)
        {
            _hiddenTrimTimer?.Stop();
            _hiddenResourcesReleased = false;
            return;
        }

        if (_hiddenResourcesReleased || _isClosingApp)
        {
            return;
        }

        if (_hiddenTrimTimer is null)
        {
            _hiddenTrimTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = HiddenTrimDelay };
            _hiddenTrimTimer.Tick += (_, _) =>
            {
                _hiddenTrimTimer.Stop();
                ReleaseHiddenResources();
            };
        }

        _hiddenTrimTimer.Stop();
        _hiddenTrimTimer.Start();
    }

    private void ReleaseHiddenResources()
    {
        if (_isClosingApp || (IsVisible && WindowState != WindowState.Minimized))
        {
            return;
        }

        _hiddenResourcesReleased = true;
        MainMapControl.ReleaseHiddenResources();

        // One compacting collection, large object heap included, so the freed memory goes back to
        // Windows instead of staying committed. Only runs while nothing is on screen.
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }
}
