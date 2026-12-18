using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Hisa.App;

/// <summary>Pop-out host for the Threat Tracker. Closing hides it (and switches the tracker to Hidden).</summary>
public partial class ThreatTrackerWindow : Window
{
    private readonly DispatcherTimer _saveTimer = new() { Interval = TimeSpan.FromMilliseconds(350) };
    private readonly MainWindowViewModel? _main;
    private bool _shutdown;
    private bool _restored;
    private bool _applyingPlacement;
    private readonly BorderlessWindowResize _chrome;

    public ThreatTrackerWindow()
    {
        InitializeComponent();
        _chrome = new BorderlessWindowResize(this);
        foreach (var grip in new Control[]
                 {
                     ResizeNorth, ResizeSouth, ResizeWest, ResizeEast,
                     ResizeNorthWest, ResizeNorthEast, ResizeSouthWest, ResizeSouthEast
                 })
        {
            _chrome.AddGrip(grip);
        }
        _chrome.AddDragArea(Panel.Header);
        _saveTimer.Tick += async (_, _) => { _saveTimer.Stop(); await SavePlacementAsync(); };
        Closing += (_, e) =>
        {
            _chrome.Cancel();
            if (_shutdown) return;
            e.Cancel = true;
            _main?.HideThreatTracker();
        };
        PositionChanged += (_, _) => ScheduleSave();
        PropertyChanged += (_, e) =>
        {
            if (e.Property == BoundsProperty) ScheduleSave();
        };
    }

    public ThreatTrackerWindow(MainWindowViewModel main) : this()
    {
        _main = main;
        DataContext = main.ThreatTracker;
        Panel.DockRequested += floating =>
        {
            if (floating) main.DockThreatTracker();
            else main.PopOutThreatTracker();
        };
        Panel.HideRequested += main.HideThreatTracker;
    }

    public async Task ShowTrackerAsync()
    {
        if (_main is null || _shutdown) return;
        if (!_restored)
        {
            var saved = await _main.GetThreatTrackerPlacementAsync();
            var restored = IntelHistoryPlacement.Restore(saved,
                Screens.All.Select(s => new IntelHistoryScreen(s.DisplayName, s.WorkingArea, s.Scaling, s.IsPrimary)).ToList(),
                340, 620);
            _applyingPlacement = true;
            Width = restored.Width;
            Height = restored.Height;
            Position = new PixelPoint(restored.PositionX, restored.PositionY);
            _applyingPlacement = false;
            _restored = true;
        }

        Show();
    }

    public void Shutdown()
    {
        _shutdown = true;
        _saveTimer.Stop();
        _ = SavePlacementAsync();
        Close();
    }

    private void ScheduleSave()
    {
        if (_applyingPlacement || !_restored || _main is null) return;
        _saveTimer.Stop();
        _saveTimer.Start();
    }

    private async Task SavePlacementAsync()
    {
        if (_main is null || !_restored) return;
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var area = screen?.WorkingArea;
        await _main.SaveThreatTrackerPlacementAsync(new WindowPlacementState
        {
            Width = Bounds.Width > 0 ? Bounds.Width : Width,
            Height = Bounds.Height > 0 ? Bounds.Height : Height,
            PositionX = Position.X,
            PositionY = Position.Y,
            WindowState = "Normal",
            ScreenDisplayName = screen?.DisplayName,
            ScreenScaling = screen?.Scaling,
            ScreenWorkingAreaX = area?.X,
            ScreenWorkingAreaY = area?.Y,
            ScreenWorkingAreaWidth = area?.Width,
            ScreenWorkingAreaHeight = area?.Height,
            ScreenOffsetX = area is { } bounds ? Position.X - bounds.X : null,
            ScreenOffsetY = area is { } rect ? Position.Y - rect.Y : null
        });
    }
}
