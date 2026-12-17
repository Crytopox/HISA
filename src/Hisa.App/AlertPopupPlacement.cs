using Avalonia;
using Hisa.Core.Models;

namespace Hisa.App;

internal static class AlertPopupPlacement
{
    internal static AlertPopupMonitorPlacement Capture(IntelHistoryScreen screen, PixelPoint position)
    {
        var area = screen.WorkingArea;
        var scale = Scale(screen);
        return new(screen.Name, area.X, area.Y, area.Width, area.Height,
            (position.X - (double)area.X) / scale, (position.Y - (double)area.Y) / scale);
    }

    internal static PixelPoint Restore(AlertPopupMonitorPlacement saved, IReadOnlyList<IntelHistoryScreen> screens,
        Size popupSize, PixelPoint legacyPosition, IntelHistoryScreen? ownerScreen)
    {
        var named = screens.Where(screen => !string.IsNullOrEmpty(saved.DisplayName) &&
            screen.Name == saved.DisplayName).ToList();
        var target = named.Count == 1 ? named[0] : screens.FirstOrDefault(screen =>
            screen.WorkingArea == new PixelRect(saved.WorkAreaX, saved.WorkAreaY, saved.WorkAreaWidth, saved.WorkAreaHeight));
        target ??= ownerScreen ?? screens.FirstOrDefault(screen => screen.IsPrimary) ?? screens.FirstOrDefault();
        if (target is null) return legacyPosition;

        var area = target.WorkingArea;
        var scale = Scale(target);
        var maxX = Math.Max(area.X, area.Right - Math.Ceiling(popupSize.Width * scale));
        var maxY = Math.Max(area.Y, area.Bottom - Math.Ceiling(popupSize.Height * scale));
        return new(
            (int)Math.Clamp(Math.Round(area.X + saved.OffsetX * scale), area.X, maxX),
            (int)Math.Clamp(Math.Round(area.Y + saved.OffsetY * scale), area.Y, maxY));
    }

    private static double Scale(IntelHistoryScreen screen) =>
        screen.Scaling > 0 && double.IsFinite(screen.Scaling) ? screen.Scaling : 1;
}
