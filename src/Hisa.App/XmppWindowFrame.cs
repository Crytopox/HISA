using System.Runtime.InteropServices;
using Avalonia.Controls;

namespace Hisa.App;

/// <summary>
/// Native frame tweaks for borderless windows that keep a resizable Win32 frame (extended client area),
/// so Windows snap and PowerToys FancyZones can manage them.
/// </summary>
internal static class XmppWindowFrame
{
    private const int DwmwaBorderColor = 34;
    private const uint DwmwaColorNone = 0xFFFFFFFE;

    /// <summary>Removes the thin accent border Windows 11 draws around framed windows. No-op elsewhere.</summary>
    public static void HideSystemBorder(Window window)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        try
        {
            if (window.TryGetPlatformHandle() is not { } handle || handle.Handle == IntPtr.Zero) return;
            var color = DwmwaColorNone;
            _ = DwmSetWindowAttribute(handle.Handle, DwmwaBorderColor, ref color, sizeof(uint));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref uint value, int size);
}
