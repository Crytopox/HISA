using Avalonia;

namespace Hisa.App.Tests;

public sealed class AlertPopupPlacementTests
{
    private static readonly IntelHistoryScreen Primary = new("Primary", new(0, 0, 1920, 1040), 1, true);
    private static readonly Size PopupSize = new(250, 320);

    [Fact]
    public void RestoresDraggedPopupOnItsSavedMonitorAfterOriginAndScaleChange()
    {
        var left = new IntelHistoryScreen("Alerts", new(-1920, -200, 1920, 1040), 1, false);
        var saved = AlertPopupPlacement.Capture(left, new(-1820, -140));
        Assert.Equal(new PixelPoint(-1820, -140),
            AlertPopupPlacement.Restore(saved, [Primary, left], PopupSize, new(700, 200), Primary));

        var moved = left with { WorkingArea = new(1920, 100, 2560, 1400), Scaling = 1.5 };
        Assert.Equal(new PixelPoint(2070, 190),
            AlertPopupPlacement.Restore(saved, [Primary, moved], PopupSize, new(700, 200), Primary));
    }

    [Fact]
    public void IdenticalMonitorNamesUseTheSavedWorkArea()
    {
        var left = new IntelHistoryScreen(Primary.Name, new(-1920, 0, 1920, 1040), 1, false);
        var saved = AlertPopupPlacement.Capture(left, new(-1450, 80));
        Assert.Equal(new PixelPoint(-1450, 80),
            AlertPopupPlacement.Restore(saved, [Primary, left], PopupSize, new(700, 200), Primary));
    }

    [Fact]
    public void DisconnectedMonitorFallsBackToTheMainWindowMonitorAndClampsToIt()
    {
        var removed = new IntelHistoryScreen("Removed", new(1920, 0, 2400, 1600), 1, false);
        var saved = AlertPopupPlacement.Capture(removed, new(4020, 1170));
        var owner = new IntelHistoryScreen("Owner", new(-1280, 0, 1280, 920), 1, false);

        Assert.Equal(new PixelPoint(-250, 600),
            AlertPopupPlacement.Restore(saved, [Primary, owner], PopupSize, new(700, 200), owner));
    }
}
