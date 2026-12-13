using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Threading;
using Tmds.DBus.Protocol;

namespace Hisa.App;

public partial class MainWindow
{
    private TrayIcon? _trayIcon;
    private bool _hiddenToTray;

    internal void InitializeTray(Application app, IClassicDesktopStyleApplicationLifetime desktop)
    {
        void CreateTray()
        {
            var menu = new NativeMenu();
            void Add(string label, Action action)
            {
                var item = new NativeMenuItem { Header = label };
                item.Click += (_, _) => Dispatcher.UIThread.Post(action);
                menu.Items.Add(item);
            }

            Add("Open HISA", RestoreFromTray);
            menu.Items.Add(new NativeMenuItemSeparator());
            Add("Jabber Client", () => ShowXmppWindow());
            Add("Intel History", OpenTrayIntelHistory);
            Add("Fleet Boost Tracker", () => OnOpenFleetBoostTrackerClicked(this, new()));
            Add("Mining Sites Tracker", () => OpenMiningSitesWindow());
            Add("Mining Stats", () => OnOpenMiningStatsWindowClicked(this, new()));
            Add("Preferences", () => OnOpenPreferencesClicked(this, new()));
            menu.Items.Add(new NativeMenuItemSeparator());
            Add("Quit", () => desktop.Shutdown());

            var icon = new TrayIcon { Icon = Icon, ToolTipText = "HISA", Menu = menu };
            // Avalonia 12 creates the platform tray icon (and its menu exporter) only once the icon is attached to the
            // app, so attach first; no exporter then means this platform has no tray.
            TrayIcon.SetIcons(app, new TrayIcons { icon });
            if (icon.NativeMenuExporter is null)
            {
                TrayIcon.SetIcons(app, null);
                icon.Dispose();
                return;
            }

            icon.Clicked += (_, _) => Dispatcher.UIThread.Post(RestoreFromTray);
            _trayIcon = icon;
        }

        if (!OperatingSystem.IsLinux())
        {
            CreateTray();
            return;
        }

        // A Linux tray implementation can exist even when the desktop has no
        // active host. Restore the main window if the host vanishes.
        var trayMonitor = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) };
        var probing = false;
        string? activeHost = null;
        async void RefreshTray(object? sender, EventArgs args)
        {
            if (probing || _isClosingApp) return;
            probing = true;
            try
            {
                var host = await GetLinuxTrayHostAsync();
                if (_isClosingApp) return;

                if (_trayIcon is not null && host == activeHost) return;
                if (_trayIcon is not null)
                {
                    TrayIcon.SetIcons(app, null);
                    _trayIcon = null;
                    if (_hiddenToTray) RestoreFromTray();
                }

                if (host is not null) CreateTray();
                activeHost = host;
            }
            finally { probing = false; }
        }

        trayMonitor.Tick += RefreshTray;
        desktop.Exit += (_, _) =>
        {
            trayMonitor.Stop();
            DropTrayProbeConnection();
        };
        trayMonitor.Start();
        RefreshTray(null, EventArgs.Empty);
    }

    // The probe runs every 3 s on the UI thread (never concurrently), so one session-bus connection
    // is kept and reused; it is dropped and reopened after any failure.
    private static DBusConnection? _trayProbeConnection;
    private static string? _trayProbeAddress;

    private static void DropTrayProbeConnection()
    {
        _trayProbeConnection?.Dispose();
        _trayProbeConnection = null;
        _trayProbeAddress = null;
    }

    private static async Task<string?> GetLinuxTrayHostAsync()
    {
        const string watcher = "org.kde.StatusNotifierWatcher";
        try
        {
            if (DBusAddress.Session is not { Length: > 0 } address)
            {
                DropTrayProbeConnection();
                return null;
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(1));
            if (_trayProbeConnection is null || _trayProbeAddress != address)
            {
                DropTrayProbeConnection();
                var created = new DBusConnection(address);
                _trayProbeConnection = created;
                _trayProbeAddress = address;
                await created.ConnectAsync().AsTask().WaitAsync(timeout.Token);
            }

            var connection = _trayProbeConnection;

            MessageBuffer ownerMessage;
            {
                using var ownerRequest = connection.GetMessageWriter();
                ownerRequest.WriteMethodCallHeader("org.freedesktop.DBus", "/org/freedesktop/DBus",
                    "org.freedesktop.DBus", "GetNameOwner", "s");
                ownerRequest.WriteString(watcher);
                ownerMessage = ownerRequest.CreateMessage();
            }
            var owner = await connection.CallMethodAsync(ownerMessage,
                static (message, _) => message.GetBodyReader().ReadString()).WaitAsync(timeout.Token);

            MessageBuffer hostMessage;
            {
                using var hostRequest = connection.GetMessageWriter();
                hostRequest.WriteMethodCallHeader(owner, "/StatusNotifierWatcher", "org.freedesktop.DBus.Properties", "Get", "ss");
                hostRequest.WriteString(watcher);
                hostRequest.WriteString("IsStatusNotifierHostRegistered");
                hostMessage = hostRequest.CreateMessage();
            }
            var available = await connection.CallMethodAsync(hostMessage, static (message, _) =>
            {
                var reader = message.GetBodyReader();
                reader.ReadSignature("b");
                return reader.ReadBool();
            }).WaitAsync(timeout.Token);
            return available ? owner : null;
        }
        catch (DBusErrorReplyException)
        {
            // A method error (e.g. no watcher owns the name) leaves the connection usable.
            return null;
        }
        catch (Exception ex) when (ex is DBusExceptionBase
            or IOException or OperationCanceledException or InvalidOperationException or System.Net.Sockets.SocketException)
        {
            DropTrayProbeConnection();
            return null;
        }
    }

    private async void OpenTrayIntelHistory()
    {
        await ShowIntelHistoryAsync();
        if (_intelHistoryWindow is { IsVisible: true } history) ShowAndActivate(history);
    }

    private void RestoreFromTray()
    {
        if (_isClosingApp) return;
        _hiddenToTray = false;
        ShowAndActivate(this);
    }

    private static void ShowAndActivate(Window window)
    {
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        if (!window.IsVisible) window.Show();
        window.Activate();
    }

    private void OnMainWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (!_isClosingApp && !e.IsProgrammatic && e.CloseReason == WindowCloseReason.WindowClosing &&
            ShouldHideMapToTrayOnClose())
        {
            e.Cancel = true;
            _hiddenToTray = true;
            Hide();
            return;
        }

        if (_isClosingApp) return;
        _isClosingApp = true;
        _boundVm?.BeginApplicationShutdown();
        SaveWindowPlacementNow();
        SaveViewportNow();
        SaveSelectedViewModeNow();
        DetachXmpp();
        CloseAuxiliaryWindows();
    }

    private bool ShouldHideMapToTrayOnClose()
    {
        if (_trayIcon is null) return false;
        if (_boundVm?.CloseMapExitsApp == false && HasOpenToolWindows()) return true;
        return _boundVm?.KeepRunningInTray == true;
    }

    private bool HasOpenToolWindows() =>
        IsOpenToolWindow(_xmppWindow) ||
        IsOpenToolWindow(_intelHistoryWindow) ||
        IsOpenToolWindow(_fleetBoostTrackerWindow) ||
        IsOpenToolWindow(_probeFormationDesignerWindow) ||
        IsOpenToolWindow(_miningStatsWindow) ||
        IsOpenToolWindow(_miningSitesWindow) ||
        IsOpenToolWindow(MiningOverlayWindow.Current) ||
        IsOpenToolWindow(_jumpRouteOptimizerWindow) ||
        IsOpenToolWindow(_lyCoveragePlannerWindow) ||
        IsOpenToolWindow(_zkillmailsWindow);

    private static bool IsOpenToolWindow(Window? window) => window is { IsVisible: true };
}

