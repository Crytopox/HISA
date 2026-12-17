using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.VisualTree;

namespace Hisa.App.Tests;

public sealed class ActivityPanelLayoutVerification
{
    [AvaloniaFact]
    public void StormPanelFitsContentAndScrollsWhenItReachesTheMapHeight()
    {
        var window = new MainWindow { Width = 1200, Height = 650 };
        window.Show();
        try
        {
            var panels = window.GetVisualDescendants().OfType<Border>()
                .Where(border => border.Classes.Contains("activity-panel")).ToArray();
            Assert.Equal(7, panels.Length);
            foreach (var border in panels) border.IsVisible = false;
            var panel = panels[4];
            panel.IsVisible = true;
            var mapArea = Assert.IsType<Grid>(panel.Parent);
            var grid = Assert.IsType<Grid>(panel.Child);
            var scroll = grid.Children.OfType<ScrollViewer>().Single();
            var list = Assert.IsType<ItemsControl>(scroll.Content);
            var now = DateTimeOffset.UtcNow;
            var card = new StormOverlayCard(now.AddHours(-1), now)
            {
                SolarSystemId = 1, CenterSystemName = "J-2KQ", ConstellationName = "U-3HAO",
                RegionName = "Delve", StormTypeLabel = "Electrical", StormTypeRole = "Overlay.Electrical",
                CoverageSummary = "Affected systems: 12", StrengthSummary = "Center 1 | Strong 3 | Weak 8"
            };
            list.ItemsSource = new[] { card };
            window.UpdateLayout();
            var shortHeight = panel.Bounds.Height;
            Assert.InRange(shortHeight, 40, 200);
            list.ItemsSource = Enumerable.Repeat(card, 80).ToArray();
            window.UpdateLayout();
            Assert.True(panel.Bounds.Height > shortHeight);
            Assert.True(scroll.Extent.Height > scroll.Viewport.Height);
            Assert.Equal(mapArea.Bounds.Height, panel.Bounds.Bottom, 1);
            Assert.Equal(mapArea.Bounds.Width, panel.Bounds.Right, 1);
        }
        finally
        {
            window.Close();
        }
    }
}
