using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Platform;
using Avalonia.Threading;
using Hisa.App.Services;
using System.ComponentModel;
using System.Linq;

namespace Hisa.App;

public partial class MiningOverlayWindow : Window
{
    private const int DefaultPositionMargin = 16;
    public static MiningOverlayWindow? Current { get; private set; }

    private bool _isApplyingWindowPlacement;
    private WindowPlacementState? _lastWindowPlacement;
    private bool _isRestoringInitialPlacement = true;
    private bool _positionResetRequested;
    private MainWindowViewModel? _subscribedVm;
    private readonly MiningCounter _counter = new();
    // 10 steps a second: every step repaints a transparent window, nearly nonstop while mining.
    // The counter is time-based, so the totals still arrive at the same moment.
    private readonly DispatcherTimer _counterTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private int _sessionVersion;

    public MiningOverlayWindow()
    {
        InitializeComponent();
        _counterTimer.Tick += (_, _) => DrawTotals();
        PropertyChanged += (_, change) =>
        {
            if (change.Property == IsVisibleProperty)
                SyncTotals(reset: true);
        };
        Opened += OnOpened;
        Closing += OnClosing;
        Closed += OnClosed;
        PositionChanged += OnWindowPositionChanged;
        DataContextChanged += OnDataContextChanged;
        SubscribeToViewModel(DataContext as MainWindowViewModel);
    }

    public MiningOverlayWindow(MainWindowViewModel vm) : this()
    {
        DataContext = vm;
    }

    internal static void ShowFor(MainWindowViewModel vm)
    {
        if (Current is not null)
        {
            return;
        }

        var overlay = new MiningOverlayWindow(vm);
        overlay.Closed += (_, _) =>
            vm.SetMiningOverlayVisibility(false, persistPreference: !vm.IsApplicationShuttingDown);
        overlay.Show();
        vm.IsMiningOverlayVisible = true;
    }

    private async void OnOpened(object? sender, EventArgs e)
    {
        Current = this;
        SyncTotals(reset: true);
        UpdateClickThrough();

        if (DataContext is not MainWindowViewModel vm)
        {
            _isRestoringInitialPlacement = false;
            return;
        }

        var placement = await vm.GetMiningOverlayWindowPlacementAsync();
        if (!ReferenceEquals(Current, this) || _positionResetRequested)
        {
            _isRestoringInitialPlacement = false;
            return;
        }

        if (placement is null)
        {
            var defaultPlacement = CreateDefaultWindowPlacement();
            ApplyWindowPlacement(defaultPlacement);
            await vm.SaveMiningOverlayWindowPlacementAsync(defaultPlacement);
            Dispatcher.UIThread.Post(() =>
            {
                _isRestoringInitialPlacement = false;
                if (ReferenceEquals(Current, this))
                {
                    UpdateClickThrough();
                }
            }, DispatcherPriority.Background);
            return;
        }

        ApplyWindowPlacement(placement);
        Dispatcher.UIThread.Post(() =>
        {
            if (ReferenceEquals(Current, this) && !_positionResetRequested)
            {
                ApplyWindowPlacement(placement);
                UpdateClickThrough();
            }
            _isRestoringInitialPlacement = false;
        }, DispatcherPriority.Background);
    }

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        SubscribeToViewModel(DataContext as MainWindowViewModel);
        SyncTotals(reset: true);
        UpdateClickThrough();
    }

    private void SubscribeToViewModel(MainWindowViewModel? vm)
    {
        if (ReferenceEquals(_subscribedVm, vm))
        {
            return;
        }

        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged -= OnViewModelPropertyChanged;
        }

        _subscribedVm = vm;
        if (_subscribedVm is not null)
        {
            _subscribedVm.PropertyChanged += OnViewModelPropertyChanged;
        }
    }

    private void OnViewModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainWindowViewModel.SessionTotals))
            SyncTotals(reset: false);
        if (e.PropertyName == nameof(MainWindowViewModel.ShowMiningOverlayPanel))
        {
            UpdateClickThrough();
        }
    }

    private void SyncTotals(bool reset)
    {
        if (!IsVisible || _subscribedVm is not { } vm || !vm.HasMiningSessionTotals)
        {
            _counterTimer.Stop();
            _counter.Reset(default, Environment.TickCount64);
            return;
        }

        if (reset || _sessionVersion != vm.MiningSessionVersion)
            _counter.Reset(vm.SessionTotals, Environment.TickCount64);
        else
            _counter.Update(vm.SessionTotals, vm.SessionTotalsTimestamp);
        _sessionVersion = vm.MiningSessionVersion;
        DrawTotals();
        if (_counter.Moving && !_counterTimer.IsEnabled)
            _counterTimer.Start();
    }

    private void DrawTotals()
    {
        var total = _counter.Read(Environment.TickCount64);
        SessionVolume.Text = $"{total.Volume:N0} m3 mined";
        SessionIsk.Text = _subscribedVm?.SessionTotals.Isk > 0 ? $"{total.Isk:N0} ISK Total" : "Price unavailable";
        if (!_counter.Moving)
            _counterTimer.Stop();
    }

    private void UpdateClickThrough()
    {
        OverlayClickThrough.Set(this, clickThrough: !IsPanelShown);
    }

    private bool IsPanelShown => DataContext is MainWindowViewModel vm && vm.ShowMiningOverlayPanel;

    private void ApplyWindowPlacement(WindowPlacementState placement)
    {
        _isApplyingWindowPlacement = true;
        try
        {
            var restoredPosition = new Avalonia.PixelPoint(placement.PositionX, placement.PositionY);
            var mainWindow = GetMainWindow();
            if (mainWindow is not null &&
                placement.MainWindowOffsetX is int mainOffsetX &&
                placement.MainWindowOffsetY is int mainOffsetY)
            {
                restoredPosition = new Avalonia.PixelPoint(
                    mainWindow.Position.X + mainOffsetX,
                    mainWindow.Position.Y + mainOffsetY);
            }

            var matchedScreen = TryFindSavedScreen(placement);
            if (mainWindow is null &&
                matchedScreen is not null &&
                placement.ScreenOffsetX is int offsetX &&
                placement.ScreenOffsetY is int offsetY)
            {
                var workingArea = matchedScreen.WorkingArea;
                restoredPosition = new Avalonia.PixelPoint(
                    workingArea.X + offsetX,
                    workingArea.Y + offsetY);
            }

            Position = restoredPosition;
        }
        finally
        {
            _isApplyingWindowPlacement = false;
        }
    }

    public void ResetPosition()
    {
        _positionResetRequested = true;
        var defaultPlacement = CreateDefaultWindowPlacement();
        ApplyWindowPlacement(defaultPlacement);

        if (DataContext is MainWindowViewModel vm)
        {
            _ = vm.SaveMiningOverlayWindowPlacementAsync(defaultPlacement);
        }
    }

    private WindowPlacementState CreateDefaultWindowPlacement()
    {
        var screen = Screens.ScreenFromWindow(this) ?? Screens.Primary;
        var workingArea = screen?.WorkingArea;
        var position = new Avalonia.PixelPoint(
            (workingArea?.X ?? 0) + DefaultPositionMargin,
            (workingArea?.Y ?? 0) + DefaultPositionMargin);

        return new WindowPlacementState
        {
            Width = ClientSize.Width,
            Height = ClientSize.Height,
            PositionX = position.X,
            PositionY = position.Y,
            WindowState = WindowState.ToString(),
            ScreenWorkingAreaX = workingArea?.X,
            ScreenWorkingAreaY = workingArea?.Y,
            ScreenWorkingAreaWidth = workingArea?.Width,
            ScreenWorkingAreaHeight = workingArea?.Height,
            ScreenOffsetX = DefaultPositionMargin,
            ScreenOffsetY = DefaultPositionMargin
        };
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        SaveWindowPlacement(waitForCompletion: true);
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _counterTimer.Stop();
        SubscribeToViewModel(null);
        if (ReferenceEquals(Current, this))
        {
            Current = null;
        }
    }

    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsPanelShown)
        {
            return;
        }

        try
        {
            BeginMoveDrag(e);
            e.Handled = true;
        }
        catch
        {
        }
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (!_isApplyingWindowPlacement && !_isRestoringInitialPlacement)
        {
            SaveWindowPlacement();
        }
    }

    private void SaveWindowPlacement(bool waitForCompletion = false)
    {
        if (_isApplyingWindowPlacement || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        WindowPlacementState? placement;
        try
        {
            placement = PlatformImpl is null ? null : CaptureWindowPlacement();
        }
        catch (ObjectDisposedException)
        {
            // Shutdown can dispose the platform window before Closing runs; fall back to the last captured placement.
            placement = null;
        }

        placement ??= _lastWindowPlacement;
        if (placement is null)
        {
            return;
        }

        _lastWindowPlacement = placement;

        if (waitForCompletion)
        {
            vm.SaveMiningOverlayWindowPlacementAsync(placement).GetAwaiter().GetResult();
        }
        else
        {
            _ = vm.SaveMiningOverlayWindowPlacementAsync(placement);
        }
    }

    private WindowPlacementState CaptureWindowPlacement()
    {
        var screen = Screens.ScreenFromWindow(this);
        var mainWindow = GetMainWindow();
        return new WindowPlacementState
        {
            Width = ClientSize.Width,
            Height = ClientSize.Height,
            PositionX = Position.X,
            PositionY = Position.Y,
            WindowState = WindowState.ToString(),
            ScreenWorkingAreaX = screen?.WorkingArea.X,
            ScreenWorkingAreaY = screen?.WorkingArea.Y,
            ScreenWorkingAreaWidth = screen?.WorkingArea.Width,
            ScreenWorkingAreaHeight = screen?.WorkingArea.Height,
            ScreenOffsetX = screen is null ? null : Position.X - screen.WorkingArea.X,
            ScreenOffsetY = screen is null ? null : Position.Y - screen.WorkingArea.Y,
            MainWindowOffsetX = mainWindow is null ? null : Position.X - mainWindow.Position.X,
            MainWindowOffsetY = mainWindow is null ? null : Position.Y - mainWindow.Position.Y
        };
    }

    private Screen? TryFindSavedScreen(WindowPlacementState placement)
    {
        if (Screens is null ||
            placement.ScreenWorkingAreaX is not int workingAreaX ||
            placement.ScreenWorkingAreaY is not int workingAreaY ||
            placement.ScreenWorkingAreaWidth is not int workingAreaWidth ||
            placement.ScreenWorkingAreaHeight is not int workingAreaHeight)
        {
            return null;
        }

        return Screens.All.FirstOrDefault(screen =>
        {
            var workingArea = screen.WorkingArea;
            return workingArea.X == workingAreaX &&
                   workingArea.Y == workingAreaY &&
                   workingArea.Width == workingAreaWidth &&
                   workingArea.Height == workingAreaHeight;
        });
    }

    private static Window? GetMainWindow()
    {
        return (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
    }
}
