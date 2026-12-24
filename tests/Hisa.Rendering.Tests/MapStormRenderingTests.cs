using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Hisa.Core.Models;
using Hisa.Rendering.Controls;
using SkiaSharp;

namespace Hisa.Rendering.Tests;

public sealed class MapStormRenderingTests
{
    [AvaloniaFact]
    public void IndicatorsReserveOneSlotPerStormAndInfoBoxUsesTheSameOrder()
    {
        var map = new MapControl();
        var center = Effect(1, StormType.Electrical, StormStrength.Center);
        var gamma = Effect(4, StormType.Gamma, StormStrength.Strong);
        var first = Effect(2, StormType.Electrical, StormStrength.Weak);
        var second = Effect(3, StormType.Electrical, StormStrength.Weak);
        var clear = Node(1, .4);
        var single = Node(1, .4, center);
        var overlap = Node(1, .4, second, gamma, first, center);

        Assert.Empty(MapControl.GetOrderedStormEffects(clear));
        Assert.Equal(new[] { center, gamma, first, second }, MapControl.GetOrderedStormEffects(overlap));
        var clearSize = map.MeasureIndicatorLabelSize(clear);
        var singleSize = map.MeasureIndicatorLabelSize(single);
        var overlapSize = map.MeasureIndicatorLabelSize(overlap);
        Assert.True(singleSize.Height > clearSize.Height);
        Assert.Equal(singleSize.Height, overlapSize.Height);
        Assert.Equal(3 * 19, overlapSize.Width - singleSize.Width);
        Assert.Empty(StormTooltips(map, clear));
        Assert.Equal(new[] { "Center Electrical storm" }, StormTooltips(map, single));
        var overlapTooltips = new[]
        {
            "Center Electrical storm", "Strong Gamma storm", "Weak Electrical storm", "Weak Electrical storm"
        };
        Assert.Equal(overlapTooltips, StormTooltips(map, overlap));

        map.ShowIndicatorStormIcon = false;
        Assert.Equal(clearSize, map.MeasureIndicatorLabelSize(overlap));
        Assert.Equal(overlapTooltips, StormTooltips(map, overlap));
        map.InfoBoxShowStormIcon = false;
        Assert.Empty(StormTooltips(map, overlap));
        map.ShowIndicatorStormIcon = true;
        Assert.Equal(overlapSize, map.MeasureIndicatorLabelSize(overlap));
    }

    [AvaloniaTheory]
    [InlineData(MapViewMode.Region)]
    [InlineData(MapViewMode.Universe)]
    public void BackgroundBandsStayInTheirCellAndRefreshWithTheGraph(MapViewMode view)
    {
        var center = Effect(1, StormType.Electrical, StormStrength.Center);
        var weak = Effect(3, StormType.Plasma, StormStrength.Weak);
        var overlap = Node(1, .4, weak, center);
        var neighbor = Node(2, .6);
        var map = new MapControl
        {
            Graph = Graph(overlap, neighbor),
            ViewMode = view,
            NodeBackgroundColorMode = MapNodeColorMode.Storms,
            NodeColorMode = MapNodeColorMode.Storms,
            StretchToWindow = true
        };
        map.Measure(new Size(400, 300));
        map.Arrange(new Rect(0, 0, 400, 300));

        SKColor Pixel(SKBitmap image, double x, double y)
        {
            var point = map.WorldToScreen(new Point(x, y));
            return image.GetPixel((int)Math.Round(point.X), (int)Math.Round(point.Y));
        }

        // Wait for the Voronoi geometry on a cold cache before sampling the fills.
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            using var frame = Render(map);
            var pixel = Pixel(frame, .35, .46);
            return pixel.Blue > pixel.Red + 30;
        }, TimeSpan.FromSeconds(5)), "The electrical band never became visible.");

        using var bands = RenderSettled(map);
        var blue = Pixel(bands, .35, .46);
        var red = Pixel(bands, .45, .46);
        var background = Pixel(bands, .54, .46);
        Assert.True(blue.Blue > blue.Red + 30, $"Expected the electrical band, got {blue}.");
        Assert.True(red.Red > red.Blue + 10, $"Expected the plasma band, got {red}.");
        Assert.Equal(new SKColor(0x0D, 0x13, 0x1D), background);
        Assert.Equal(new SKColor(0x49, 0xBB, 0xFF), Pixel(bands, .4, .5)); // intensified Center Electrical

        var single = Node(1, .4, center);
        map.Graph = Graph(single, neighbor);
        if (view == MapViewMode.Universe) Assert.Equal(0, map.UniverseCachedTileCount);
        using var solid = RenderSettled(map);
        var solidBlue = Pixel(solid, .35, .46);
        AssertSameFill(blue, solidBlue);
        Assert.Equal(solidBlue, Pixel(solid, .45, .46));
        Assert.Equal(background, Pixel(solid, .54, .46));
        Assert.Equal(new[] { "Center Electrical storm" }, StormTooltips(map, single));

        var sameTypeOverlap = Node(1, .4, weak, Effect(4, StormType.Plasma, StormStrength.Weak));
        map.Graph = Graph(sameTypeOverlap, neighbor);
        using var sameColorBands = RenderSettled(map);
        AssertSameFill(red, Pixel(sameColorBands, .35, .46));
        AssertSameFill(red, Pixel(sameColorBands, .45, .46));
        Assert.Equal(new[] { "Weak Plasma storm", "Weak Plasma storm" }, StormTooltips(map, sameTypeOverlap));
    }

    [AvaloniaTheory]
    [InlineData(1.0)]
    [InlineData(1.5)]
    [InlineData(2.0)]
    public void UniverseStormEdgesStayStableThroughZoomAndGraphRefresh(double scaling)
    {
        const int width = 1024;
        const int height = 512;
        var plasma = Effect(1, StormType.Plasma, StormStrength.Strong);
        var electrical = Effect(2, StormType.Electrical, StormStrength.Strong);
        var map = new MapControl
        {
            Graph = Graph(Node(1, .46, plasma), Node(2, .52, plasma)),
            ViewMode = MapViewMode.Universe,
            NodeBackgroundColorMode = MapNodeColorMode.Storms,
            StretchToWindow = true,
            UniverseRenderScalingOverride = scaling
        };
        map.Measure(new Size(width, height));
        map.Arrange(new Rect(0, 0, width, height));

        SKBitmap Draw() => Render(map, width, height, scaling);

        void Settle()
        {
            for (var i = 0; i < 32 && map.UniverseBakeTimerActive; i++)
            {
                map.OnUniverseIdleBakeTick();
            }
            Assert.False(map.UniverseBakeTimerActive);
        }

        int DevicePixel(double coordinate) => (int)Math.Round(coordinate * scaling);
        SKColor Sample(SKBitmap frame, Point point) => frame.GetPixel(DevicePixel(point.X), DevicePixel(point.Y));
        var sampleWorld = new Point(.49, .52);

        using (Draw()) { }
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return map.HasVoronoiGeometry;
        }, TimeSpan.FromSeconds(5)));
        Thread.Sleep(180);
        Settle();
        Assert.True(map.UniverseCachedTileCount > 1);

        map.ZoomBy(12);
        map.PanBy(.25, .25);
        var edge = map.WorldToScreen(sampleWorld);
        var tileBoundary = new Point(512.25, edge.Y);
        var linkY = DevicePixel(map.WorldToScreen(new Point(.5, .5)).Y);
        var tileBoundaryPixel = DevicePixel(tileBoundary.X);
        var leftFill = new Point(edge.X - 12, edge.Y);
        var rightFill = new Point(edge.X + 12, edge.Y);
        var fallbackCount = map.UniverseBaseFallbackCount;
        using var live = Draw();
        Assert.Equal(fallbackCount + 1, map.UniverseBaseFallbackCount);
        var fill = Sample(live, leftFill);
        Assert.NotEqual(fill, live.GetPixel(tileBoundaryPixel, linkY));
        Assert.True(fill.Red > fill.Blue + 30);

        void AssertEdges(SKBitmap frame)
        {
            AssertSameFill(fill, Sample(frame, leftFill));
            AssertSameFill(fill, Sample(frame, rightFill));
            for (var x = DevicePixel(edge.X - 10); x <= DevicePixel(edge.X + 10); x++)
            {
                if (Math.Abs((x + .5) / scaling - edge.X) > 2)
                {
                    AssertSameFill(fill, frame.GetPixel(x, DevicePixel(edge.Y)));
                }
            }

            for (var x = DevicePixel(tileBoundary.X - 3); x <= DevicePixel(tileBoundary.X + 3); x++)
            {
                var pixel = frame.GetPixel(x, DevicePixel(tileBoundary.Y));
                Assert.True(Math.Abs(fill.Red - pixel.Red) <= 1,
                    $"Tile boundary at {tileBoundary}: expected {fill} at device x={x}, got {pixel}.");
            }
        }

        void AssertLinkCrossesTileUnchanged(SKBitmap frame)
        {
            for (var x = tileBoundaryPixel - 4; x <= tileBoundaryPixel + 4; x++)
            {
                AssertSameFill(live.GetPixel(x, linkY), frame.GetPixel(x, linkY));
            }
        }

        AssertEdges(live);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(1, map.UniversePendingTileCount);
        Assert.Equal(1, map.UniverseBakedZoom);
        using (var partial = Draw())
        {
            AssertEdges(partial);
            AssertLinkCrossesTileUnchanged(partial);
        }

        Settle();
        Assert.Equal(12, map.UniverseBakedZoom);
        Assert.Equal(0, map.UniversePendingTileCount);
        fallbackCount = map.UniverseBaseFallbackCount;
        using (var settled = Draw())
        {
            AssertEdges(settled);
            AssertLinkCrossesTileUnchanged(settled);
        }
        Assert.Equal(fallbackCount, map.UniverseBaseFallbackCount);

        map.Graph = Graph(Node(1, .46, plasma), Node(2, .52, plasma));
        using (var unchanged = Draw())
        {
            AssertLinkCrossesTileUnchanged(unchanged);
        }

        map.Graph = Graph(Node(1, .46, plasma), Node(2, .52, electrical));
        var refreshedRevision = map.UniverseSceneRevision;
        SKColor changedFill;
        using (var refreshed = Draw())
        {
            Assert.Equal(refreshedRevision, map.UniverseSceneRevision);
            AssertSameFill(fill, Sample(refreshed, leftFill));
            changedFill = Sample(refreshed, rightFill);
            Assert.True(changedFill.Blue > changedFill.Red + 30, $"Expected the updated storm fill, got {changedFill}.");
        }

        Thread.Sleep(180);
        Settle();
        using (var refreshedTiles = Draw())
        {
            AssertSameFill(fill, Sample(refreshedTiles, leftFill));
            AssertSameFill(changedFill, Sample(refreshedTiles, rightFill));
        }

        map.PanBy(-250, 0);
        Assert.True(map.WorldToScreen(new Point(.46, .5)).X < -220);
        using var offscreenOwner = Draw();
        AssertSameFill(fill, Sample(offscreenOwner, map.WorldToScreen(new Point(.485, sampleWorld.Y))));
    }

    private static void AssertSameFill(SKColor expected, SKColor actual)
    {
        // Skia can round gradient and solid brush compositing differently (by up to 2 since SkiaSharp 3).
        Assert.InRange(Math.Abs(expected.Red - actual.Red), 0, 2);
        Assert.InRange(Math.Abs(expected.Green - actual.Green), 0, 2);
        Assert.InRange(Math.Abs(expected.Blue - actual.Blue), 0, 2);
    }

    private static StormEffect Effect(long center, StormType type, StormStrength strength) =>
        new() { CenterSolarSystemId = center, Type = type, Strength = strength };

    private static MapNode Node(long id, double x, params StormEffect[] effects) =>
        new() { Id = id, Name = "A", X = x, Y = .5, StormEffects = effects };

    private static MapGraph Graph(MapNode first, MapNode second) => new()
    {
        Nodes = [first, second],
        Links =
        [
            new MapLink { FromId = first.Id, ToId = second.Id },
            new MapLink { FromId = second.Id, ToId = first.Id }
        ]
    };

    private static string?[] StormTooltips(MapControl map, MapNode node) =>
        map.BuildNodeOverlay(node, 360).Elements.Select(element => element.Tooltip)
            .Where(tooltip => tooltip?.EndsWith(" storm", StringComparison.Ordinal) == true)
            .ToArray();

    private static SKBitmap RenderSettled(MapControl map)
    {
        if (map.ViewMode == MapViewMode.Universe)
        {
            using (Render(map)) { }
            Thread.Sleep(180);
            map.OnUniverseIdleBakeTick();
            Assert.True(map.UniverseCachedTileCount > 0);
        }

        return Render(map);
    }

    private static SKBitmap Render(MapControl map, int width = 400, int height = 300, double scaling = 1)
    {
        // Use a visible device transform for direct drawing. Avalonia 11.3.7's hidden
        // bitmap DPI transform can be applied again after a clip is popped.
        using var bitmap = new RenderTargetBitmap(new PixelSize((int)(width * scaling), (int)(height * scaling)));
        using (var context = bitmap.CreateDrawingContext(true))
        using (context.PushTransform(Matrix.CreateScale(scaling, scaling)))
            map.Render(context);
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        return SKBitmap.Decode(stream);
    }
}
