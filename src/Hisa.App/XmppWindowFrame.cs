using System.Runtime.InteropServices;
using Avalonia.Controls;
using Avalonia.Threading;

namespace Hisa.App;

/// <summary>
/// Native frame tweaks for borderless windows that keep a resizable Win32 frame (extended client area),
/// so Windows snap and PowerToys FancyZones can manage them.
/// </summary>
internal static class XmppWindowFrame
{
    private const int DwmwaNcRenderingPolicy = 2;
    private const uint DwmNcrpDisabled = 1;
    private const int DwmwaBorderColor = 34;
    private const uint DwmwaColorNone = 0xFFFFFFFE;

    /// <summary>
    /// Keeps the window flat like it was on Avalonia 11: square corners, no Windows shadow and no Windows border,
    /// so the app's own 1px border is the whole frame. Avalonia 12 turns Windows' frame drawing back on whenever the
    /// window is shown or changes state, so it is re-applied after each of those. No-op off Windows.
    /// </summary>
    public static void KeepFlat(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        Win32Properties.SetWindowCornerPreference(window, Win32Properties.WindowCornerPreference.DoNotRound);
        window.Opened += (_, _) => ApplySoon(window);
        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowStateProperty || e.Property == Window.IsVisibleProperty) ApplySoon(window);
        };
    }

    // Runs after Avalonia has finished its own frame update for the same show/state change.
    private static void ApplySoon(Window window) => Dispatcher.UIThread.Post(() => Apply(window), DispatcherPriority.Background);

    private static void Apply(Window window)
    {
        try
        {
            if (window.TryGetPlatformHandle() is not { } handle || handle.Handle == IntPtr.Zero) return;
            var policy = DwmNcrpDisabled;
            _ = DwmSetWindowAttribute(handle.Handle, DwmwaNcRenderingPolicy, ref policy, sizeof(uint));
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                var color = DwmwaColorNone;
                _ = DwmSetWindowAttribute(handle.Handle, DwmwaBorderColor, ref color, sizeof(uint));
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);
}
