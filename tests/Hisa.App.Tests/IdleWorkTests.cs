using Avalonia.Headless.XUnit;
using Hisa.App;

namespace Hisa.App.Tests;

public sealed class IdleWorkTests
{
    [AvaloniaTheory]
    [InlineData(ThreatTrackerMode.Docked, true, false)]
    [InlineData(ThreatTrackerMode.Docked, false, true)]
    // The floating tracker stays on screen when the main window is minimized or in the tray.
    [InlineData(ThreatTrackerMode.Floating, true, false)]
    [InlineData(ThreatTrackerMode.Floating, false, false)]
    [InlineData(ThreatTrackerMode.Hidden, true, false)]
    [InlineData(ThreatTrackerMode.Hidden, false, false)]
    public void ThreatTrackerRows_WaitOnlyWhileNobodyCanSeeThem(ThreatTrackerMode mode, bool mainWindowShown, bool canWait) =>
        Assert.Equal(canWait, MainWindowViewModel.CanDeferThreatTrackerRows(mode, mainWindowShown));

    [AvaloniaTheory]
    [InlineData(0, 15_020)]
    [InlineData(44, 15_020)]
    [InlineData(50, 10_020)]
    [InlineData(59, 1_020)]
    public void UtcClock_WakesJustAfterTheNextMinute_AndAtLeastEvery15Seconds(int second, int expectedMilliseconds) =>
        Assert.Equal(expectedMilliseconds, MainWindow.GetUtcClockDelay(new DateTime(2026, 12, 24, 9, 0, second, DateTimeKind.Utc)).TotalMilliseconds);
}
