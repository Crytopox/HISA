using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Hisa.App;

namespace Hisa.App.Tests;

public sealed class SplashWindowTests
{
    [AvaloniaFact]
    public void ProgressBarSitsUnderTheTaglineFillsAndNeverMovesBackwards()
    {
        var splash = new SplashWindow();
        splash.Show();
        try
        {
            var image = splash.FindControl<Image>("SplashImage")!;
            Assert.NotNull(image.Source);

            var fill = splash.FindControl<Border>("ProgressFill")!;
            var track = splash.FindControl<Border>("ProgressTrack")!;
            var status = splash.FindControl<TextBlock>("StatusText")!;

            // Below the "New Eden. At a Glance." tagline and clear of the glowing planet horizon of the art.
            var topLeft = track.TranslatePoint(new Point(0, 0), splash)!.Value;
            Assert.Equal(250, topLeft.X);
            Assert.InRange(topLeft.Y, 348, 356);
            Assert.Equal(300, track.Bounds.Width, 1);

            splash.SetProgress(0.05, "Starting services…");
            Assert.Equal("Starting services…", status.Text);
            splash.SetProgress(0.5, "Loading map data…");
            Assert.Equal(0.5, splash.Progress);
            // The label follows the bar: it changes once the fill reaches that stage.
            Assert.Equal("Starting services…", status.Text);

            splash.SetProgress(0.2, "Stale stage");
            Assert.Equal(0.5, splash.Progress);

            splash.SetProgress(1, "Ready");
            var filled = splash.WhenFilledAsync();
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!filled.IsCompleted && DateTime.UtcNow < deadline)
            {
                Thread.Sleep(16);
                AvaloniaHeadlessPlatform.ForceRenderTimerTick();
                Dispatcher.UIThread.RunJobs();
            }

            Assert.True(filled.IsCompleted);
            Assert.Equal("Ready", status.Text);
            splash.UpdateLayout();
            Assert.Equal(300, fill.Bounds.Width, 1);
            Assert.Equal(4, fill.Bounds.Height, 1);

        }
        finally
        {
            splash.Close();
        }
    }
}
