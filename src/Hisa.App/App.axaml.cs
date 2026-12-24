using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Microsoft.Extensions.DependencyInjection;
using Hisa.Services.Xmpp;

namespace Hisa.App;

public partial class App : Application
{
    // Splash timing: never flash, never hang. If the map load is slow the main window opens anyway and finishes there.
    private static readonly TimeSpan MinimumSplashTime = TimeSpan.FromSeconds(3.5);
    private static readonly TimeSpan MaximumInitialLoadWait = TimeSpan.FromSeconds(12);
    private static readonly TimeSpan MaximumFillWait = TimeSpan.FromSeconds(1.5);

    // Splash bar layout: the view model's initial load (settings, map, intel, ...) fills 5-80%,
    // then building the main window and wiring the Jabber client take the rest.
    private const double InitialLoadStart = 0.05;
    private const double InitialLoadSpan = 0.75;

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        ThemeResources.Publish(Resources, ThemeResources.Current, true);
    }

    public override async void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = Program.Host!.Services;
            var splash = new SplashWindow();
            desktop.MainWindow = splash;
            splash.Show();
            var shownAt = Stopwatch.StartNew();
            splash.SetProgress(0.02, "Starting services…");
            await YieldToRenderAsync();

            // Resolving the view model starts its initial load (InitialLoadTask); stages it already
            // reached while being constructed are replayed, later ones arrive through the event.
            var themes = services.GetRequiredService<ThemeService>();
            await themes.InitializeAsync();
            var vm = services.GetRequiredService<MainWindowViewModel>();
            void OnInitialLoadProgress(double fraction, string status)
                => splash.SetProgress(InitialLoadStart + InitialLoadSpan * fraction, status);
            vm.InitialLoadProgressChanged += OnInitialLoadProgress;
            foreach (var (fraction, status) in vm.InitialLoadStages)
            {
                OnInitialLoadProgress(fraction, status);
            }

            _ = vm.InitialLoadTask.ContinueWith(_ =>
            {
                // Let MainWindow surface load errors in its status bar.
            }, TaskScheduler.Default);

            try
            {
                // Wait for the map and settings so the main window opens ready (and at its saved placement).
                await Task.WhenAny(vm.InitialLoadTask, Task.Delay(MaximumInitialLoadWait));
            }
            finally
            {
                vm.InitialLoadProgressChanged -= OnInitialLoadProgress;
            }

            splash.SetProgress(0.86, "Preparing workspace…");
            await YieldToRenderAsync();
            var mainWindow = services.GetRequiredService<MainWindow>();

            splash.SetProgress(0.94, "Connecting services…");
            await YieldToRenderAsync();
            var xmpp = services.GetRequiredService<XmppClientService>();
            var xmppPortraits = services.GetRequiredService<XmppFeedPortraitLoader>();

            splash.SetProgress(1, "Ready");
            await Task.WhenAny(splash.WhenFilledAsync(), Task.Delay(MaximumFillWait));
            var remaining = MinimumSplashTime - shownAt.Elapsed;
            if (remaining > TimeSpan.Zero)
                await Task.Delay(remaining);

            desktop.MainWindow = mainWindow;
            desktop.ShutdownMode = ShutdownMode.OnMainWindowClose;
            // Tray last, so its "Open HISA" item cannot surface the main window while the splash is still up.
            mainWindow.InitializeTray(this, desktop);
            mainWindow.Show();
            if (themes.Warning is { } notice) vm.ShowThemeNotice(notice);
            splash.Close();
            // Only now may anything else show or sound: held alerts, the restored Jabber window, the Jabber connection.
            mainWindow.CompleteStartup();
            mainWindow.AttachXmpp(xmpp, xmppPortraits);
            xmpp.DesktopReady();
        }

        base.OnFrameworkInitializationCompleted();
    }

    // Synchronous startup steps block the UI thread; give the renderer a frame so the bar visibly moves between them.
    private static Task YieldToRenderAsync() => Task.Delay(16);
}
