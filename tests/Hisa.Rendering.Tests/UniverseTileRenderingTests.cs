using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Hisa.Core.Models;
using Hisa.Core.Theming;
using Hisa.Rendering.Controls;
using SkiaSharp;

namespace Hisa.Rendering.Tests;

public sealed class UniverseTileRenderingTests
{
    [AvaloniaFact]
    public void SwitchingAppearanceReplacesTilesWithoutChangingTheCameraOrGraph()
    {
        var map = CreateMap();
        map.PanBy(12, -8);
        var graph = map.Graph;
        var center = map.WorldToScreen(new Point(.5, .5));
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.True(map.UniverseCachedTileCount + map.UniversePendingTileCount > 0);
        var revision = map.UniverseSceneRevision;
        map.Appearance = new MapControl.MapRenderTheme(ThemeCatalog.Resolve(ThemeCatalog.BuiltIn(ThemeCatalog.Light)));
        Assert.Equal(0, map.UniverseCachedTileCount + map.UniversePendingTileCount);
        Assert.True(map.UniverseSceneRevision > revision);
        Render(map);
        Assert.Same(graph, map.Graph);
        Assert.Equal(center, map.WorldToScreen(new Point(.5, .5)));
        Assert.Equal(Avalonia.Media.Color.Parse("#EDF2F6"), map.Appearance.C("Map.Canvas"));
        map.ReleaseHiddenResources();
    }

    [AvaloniaFact]
    public void PanReusesTileAndGraphChangeDiscardsIt()
    {
        var map = CreateMap();
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(1, map.UniverseCachedTileCount);

        var builds = map.UniverseTileBuildCount;
        var revision = map.UniverseSceneRevision;

        map.PanBy(12, -8);
        Render(map);
        Assert.Equal(builds, map.UniverseTileBuildCount);
        Assert.Equal(1, map.UniverseCachedTileCount);

        map.Graph = CreateTileGraph(0.7);
        Assert.Equal(0, map.UniverseCachedTileCount);
        Assert.True(map.UniverseSceneRevision > revision);
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(0, map.UniverseCachedTileCount);
        Assert.Equal(1, map.UniversePendingTileCount);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(2, map.UniverseCachedTileCount);

        map.Graph = CreateTileGraph(0.3);
        Assert.Equal(0, map.UniverseCachedTileCount);
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        map.OnUniverseIdleBakeTick();
        Assert.Equal(2, map.UniverseCachedTileCount);
    }

    [AvaloniaFact]
    public void OverlayOnlyGraphRefreshKeepsTilesUnlessFillDependsOnLiveData()
    {
        var layout = new object();
        MapGraph WithLayout(MapGraph graph, bool storm = false) => new()
        {
            Nodes = graph.Nodes.Select(n => new MapNode
            {
                Id = n.Id, Name = n.Name, X = n.X, Y = n.Y, Security = n.Security,
                StormEffects = storm && n.Id == 1
                    ? [new StormEffect { CenterSolarSystemId = 1, Type = default, Strength = StormStrength.Strong }]
                    : []
            }).ToList(),
            Links = graph.Links,
            LayoutKey = layout
        };

        var map = CreateMap();
        map.Graph = WithLayout(CreateTileGraph(0.3));
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(1, map.UniverseCachedTileCount);
        var builds = map.UniverseTileBuildCount;

        // Same layout, new live data, Security background: tiles stay valid.
        map.Graph = WithLayout(CreateTileGraph(0.3), storm: true);
        Render(map);
        Assert.Equal(1, map.UniverseCachedTileCount);
        Assert.Equal(builds, map.UniverseTileBuildCount);

        // A background that reads live data must re-bake.
        map.NodeBackgroundColorMode = MapNodeColorMode.Storms;
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(1, map.UniverseCachedTileCount);
        map.Graph = WithLayout(CreateTileGraph(0.3));
        Assert.Equal(0, map.UniverseCachedTileCount);
    }

    [AvaloniaFact]
    public void LinkAnimationFramesReuseTheCachedUniverseSceneUntilItChanges()
    {
        var map = new MapControl
        {
            Graph = CreateTileGraph(0.3),
            ViewMode = MapViewMode.Universe,
            EnableLinkAnimations = true
        };
        var window = new Window { Width = 300, Height = 200, Content = map };
        try
        {
            window.Show();
            map.SelectedNodeId = 1;
            Dispatcher.UIThread.RunJobs();
            Assert.True(map.IsAnimationTimerRunning);

            using (RenderBitmap(map, 300, 200, 1)) { }
            var renders = map.UniverseFrameLayerRenderCount;
            Assert.True(renders > 0);

            // Animation-only frames blit the cached scene.
            using (RenderBitmap(map, 300, 200, 1)) { }
            using (RenderBitmap(map, 300, 200, 1)) { }
            Assert.Equal(renders, map.UniverseFrameLayerRenderCount);

            // Any scene change re-renders it once.
            map.PanBy(5, 5);
            using (RenderBitmap(map, 300, 200, 1)) { }
            Assert.Equal(renders + 1, map.UniverseFrameLayerRenderCount);

            map.SuspendAnimations = true;
            Assert.False(map.IsAnimationTimerRunning);
        }
        finally
        {
            window.Close();
        }
    }

    [AvaloniaFact]
    public void ZoomKeepsOldTileUntilSettledThenBuildsAtExactZoom()
    {
        var map = CreateMap();
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        var oldZoom = map.UniverseBakedZoom;

        map.ZoomBy(1.1);
        Render(map);
        Assert.Equal(oldZoom, map.UniverseBakedZoom);

        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(oldZoom * 1.1, map.UniverseBakedZoom, 6);
        Assert.True(map.UniverseTileBuildCount >= 2);
    }

    [AvaloniaFact]
    public void ViewModeChangeDropsUniverseTiles()
    {
        var map = CreateMap();
        WarmBackground(map);
        Thread.Sleep(180);
        map.OnUniverseIdleBakeTick();
        Assert.Equal(1, map.UniverseCachedTileCount);

        map.ViewMode = MapViewMode.Region;
        Assert.Equal(0, map.UniverseCachedTileCount);
    }

    [AvaloniaFact]
    public void OverlayChangesKeepTilesWhileBaseColorsInvalidateThem()
    {
        var map = CreateMap();
        WarmBackground(map);
        // WarmBackground pumps the dispatcher, so the idle timer may already have baked tiles.
        Assert.True(SpinWait.SpinUntil(() =>
        {
            if (map.UniverseCachedTileCount == 0)
                map.OnUniverseIdleBakeTick();
            return map.UniverseCachedTileCount > 0;
        }, TimeSpan.FromSeconds(5)));
        var cached = map.UniverseCachedTileCount;

        map.SelectedNodeId = 1;
        map.IntelHostileScoresByNodeId = new Dictionary<long, int> { [1] = 3 };
        Assert.Equal(cached, map.UniverseCachedTileCount);

        map.NodeColorMode = MapNodeColorMode.Region;
        Assert.Equal(cached, map.UniverseCachedTileCount);
        map.NodeBackgroundColorMode = MapNodeColorMode.Region;
        Assert.Equal(0, map.UniverseCachedTileCount);
    }

    [AvaloniaFact]
    public void SettledViewStopsBuildingAndReusesBaseOnLaterFrames()
    {
        var map = CreateMap();
        WarmBackground(map);
        Thread.Sleep(180);
        for (var i = 0; i < 32 && map.UniverseBakeTimerActive; i++)
        {
            map.OnUniverseIdleBakeTick();
        }

        Assert.False(map.UniverseBakeTimerActive);
        Assert.True(map.UniverseCachedBitmapBytes <
            map.UniverseCachedTileCount * 520L * 520L * 4L);
        var builds = map.UniverseTileBuildCount;
        var fallbacks = map.UniverseBaseFallbackCount;
        Render(map);
        Render(map);
        Assert.Equal(builds, map.UniverseTileBuildCount);
        Assert.Equal(fallbacks, map.UniverseBaseFallbackCount);
    }

    [AvaloniaFact]
    public void ResizeKeepsNodeOnWorldTransform()
    {
        foreach (var mode in new[] { MapViewMode.Region, MapViewMode.Universe })
        {
            var map = new MapControl
            {
                Graph = CreateGraph(0.5),
                ViewMode = mode,
                NodeBackgroundColorMode = MapNodeColorMode.None,
                StretchToWindow = true
            };
            Arrange(map, 400, 300);
            map.ZoomBy(6);
            Render(map, 400, 300);

            var before = map.WorldToScreen(new Point(0.5, 0.5));
            Arrange(map, 800, 300);
            var after = map.WorldToScreen(new Point(0.5, 0.5));
            using var bitmap = RenderBitmap(map, 800, 300, 1);
            using var decoded = Decode(bitmap);

            Assert.True(Math.Abs(after.X - before.X) > 20, $"{mode} resize did not move the world transform.");
            Assert.True(HasNodePixel(decoded, after), $"{mode} node is missing at {after}.");
            Assert.False(HasNodePixel(decoded, before), $"{mode} node stayed at pre-resize {before}.");
        }
    }

    [Fact]
    public void TileResolutionTracksDisplayScale()
    {
        Assert.Equal(new PixelSize(520, 520), MapControl.GetUniverseTilePixelSize(1));
        Assert.Equal(new PixelSize(1040, 1040), MapControl.GetUniverseTilePixelSize(2));
    }

    [AvaloniaFact]
    public void EditorGridDrawsSnapIntersectionsAcrossWideViewports()
    {
        var map = new MapControl
        {
            Graph = CreateGraph(0.51),
            ViewMode = MapViewMode.Region,
            ShowEditorGrid = true,
            StretchToWindow = false,
            EditorGridStep = 0.01
        };
        var node = map.Graph.Nodes[0];
        var world = new Point(node.X, node.Y);

        Arrange(map, 1600, 480);
        AssertSnapIntersection(1600, 480);
        map.ZoomBy(2);
        map.PanBy(37, -23);
        AssertSnapIntersection(1600, 480);
        Arrange(map, 1280, 520);
        AssertSnapIntersection(1280, 520);

        void AssertSnapIntersection(int width, int height)
        {
            using var rendered = RenderBitmap(map, width, height, 1);
            using var pixels = Decode(rendered);
            var center = map.WorldToScreen(world);
            Assert.True(HasNodePixel(pixels, center));

            var step = map.WorldToScreen(world + new Point(map.EditorGridStep, map.EditorGridStep)) - center;
            var x = (int)Math.Floor(center.X);
            var y = (int)Math.Floor(center.Y);
            var betweenX = (int)Math.Floor(center.X + step.X * 0.5);
            var betweenY = (int)Math.Floor(center.Y + step.Y * 0.5);
            var sampleX = (int)Math.Floor(center.X - step.X * 3.5);
            var sampleY = (int)Math.Floor(center.Y - step.Y * 3.5);
            Assert.True(Math.Max(pixels.GetPixel(x - 1, sampleY).Blue, pixels.GetPixel(x, sampleY).Blue) >
                        pixels.GetPixel(betweenX, sampleY).Blue);
            Assert.True(Math.Max(pixels.GetPixel(sampleX, y - 1).Blue, pixels.GetPixel(sampleX, y).Blue) >
                        pixels.GetPixel(sampleX, betweenY).Blue);
        }
    }

    [Fact]
    public void EvictionKeepsVisibleTilesAndRemovesOldestOffscreenFirst()
    {
        var entries = new List<((int X, int Y) Key, long Bytes, long LastUse)>
        {
            ((0, 0), 10, 1),
            ((1, 0), 10, 2),
            ((2, 0), 10, 3),
            ((3, 0), 10, 4)
        };
        var visible = new HashSet<(int X, int Y)> { (0, 0), (3, 0) };

        var evicted = MapControl.SelectUniverseTilesForEviction(entries, visible, 25);

        Assert.Equal([(1, 0), (2, 0)], evicted);
    }

    [AvaloniaFact]
    public void NodeOnTileBoundaryRemainsVisibleAtOneAndTwoTimesScale()
    {
        foreach (var scaling in new[] { 1.0, 2.0 })
        {
            var map = new MapControl
            {
                Graph = CreateTileGraph(0.5),
                ViewMode = MapViewMode.Universe,
                NodeBackgroundColorMode = MapNodeColorMode.Security,
                StretchToWindow = true,
                UniverseRenderScalingOverride = scaling
            };
            map.Measure(new Size(1024, 512));
            map.Arrange(new Rect(0, 0, 1024, 512));
            WarmBackground(map, 1024, 512);
            Thread.Sleep(180);
            for (var i = 0; i < 32 && map.UniverseBakeTimerActive; i++)
            {
                map.OnUniverseIdleBakeTick();
            }

            using var cached = RenderBitmap(map, 1024, 512, scaling);
            using var decoded = Decode(cached);
            Assert.True(HasNodePixel(decoded, new Point(512 * scaling, 256 * scaling)),
                $"Node vanished at a tile seam at {scaling}x.");
        }
    }

    [AvaloniaFact]
    public async Task FractionalWheelZoomKeepsItsAnchorAndHitTestsDuringRapidReversal()
    {
        var map = new MapControl { Graph = CreateGraph(0.55), ViewMode = MapViewMode.Universe };
        var window = new Window { Width = 800, Height = 600, Content = map };
        try
        {
            window.Show();
            map.SetViewportState(new MapViewportState { Zoom = 6, PanOffsetX = 0, PanOffsetY = 0 });
            int CountLabelPixels()
            {
                using var rendered = RenderBitmap(map, 800, 600, 1);
                using var decoded = Decode(rendered);
                return decoded.Pixels.Count(pixel => pixel.Red > 200 && pixel.Green > 200 && pixel.Blue > 200);
            }

            Assert.True(CountLabelPixels() > 0);
            var start = map.GetViewportState();
            var anchor = new Point(240, 220);
            Assert.True(map.TryScreenToWorld(anchor, out var worldAnchor));

            window.MouseWheel(anchor, new Vector(1, 0), RawInputModifiers.None);
            Assert.Equal(start.Zoom, map.GetViewportState().Zoom);
            Assert.False(map.UniverseWheelActive);

            window.MouseWheel(anchor, new Vector(0, .5), RawInputModifiers.None);
            Assert.Equal(start.Zoom * Math.Sqrt(1.1), map.GetViewportState().Zoom, 8);
            Assert.Equal(anchor.X, map.WorldToScreen(worldAnchor).X, 8);
            Assert.Equal(anchor.Y, map.WorldToScreen(worldAnchor).Y, 8);
            Assert.True(map.UniverseWheelActive);
            // Labels stay drawn while the wheel is active as long as the zoom stays inside their range.
            Assert.True(CountLabelPixels() > 0);
            var marker = map.WorldToScreen(new Point(.55, .5));
            window.MouseDown(marker, MouseButton.Left);
            window.MouseUp(marker, MouseButton.Left);
            Assert.Equal(1L, map.SelectedNodeId);
            map.SelectedNodeId = null;

            window.MouseWheel(anchor, new Vector(0, -.5), RawInputModifiers.None);
            Assert.Equal(start.Zoom, map.GetViewportState().Zoom, 8);
            Assert.Equal(start.PanOffsetX, map.GetViewportState().PanOffsetX, 8);
            Assert.Equal(start.PanOffsetY, map.GetViewportState().PanOffsetY, 8);
            await Task.Delay(180);
            Assert.False(map.UniverseWheelActive);
            Assert.True(CountLabelPixels() > 0);
            Assert.False(map.UniverseBakeTimerActive);
        }
        finally
        {
            window.Close();
        }
    }

    private static MapControl CreateMap()
    {
        var map = new MapControl
        {
            Graph = CreateTileGraph(0.3),
            ViewMode = MapViewMode.Universe,
            NodeBackgroundColorMode = MapNodeColorMode.Security
        };
        map.Measure(new Size(300, 200));
        map.Arrange(new Rect(0, 0, 300, 200));
        return map;
    }

    private static MapGraph CreateGraph(double x) => new()
    {
        Nodes = [new MapNode { Id = 1, Name = "Test", X = x, Y = 0.5 }],
        Links = []
    };

    private static MapGraph CreateTileGraph(double x) => new()
    {
        Nodes =
        [
            new MapNode { Id = 1, Name = "Test", X = x, Y = .5, Security = .2 },
            new MapNode { Id = 2, Name = "Neighbor", X = .6, Y = .5, Security = .8 }
        ],
        Links = [new MapLink { FromId = 1, ToId = 2 }]
    };

    private static void WarmBackground(MapControl map, int width = 300, int height = 200)
    {
        Render(map, width, height);
        Assert.True(SpinWait.SpinUntil(() =>
        {
            Dispatcher.UIThread.RunJobs();
            return map.HasVoronoiGeometry;
        }, TimeSpan.FromSeconds(5)));
    }

    private static void Arrange(MapControl map, int width, int height)
    {
        map.Measure(new Size(width, height));
        map.Arrange(new Rect(0, 0, width, height));
    }

    private static void Render(MapControl map)
    {
        Render(map, 300, 200);
    }

    private static void Render(MapControl map, int width, int height)
    {
        using var bitmap = RenderBitmap(map, width, height, 1);
    }

    private static SKBitmap Decode(RenderTargetBitmap bitmap)
    {
        using var stream = new MemoryStream();
        bitmap.Save(stream, PngBitmapEncoderOptions.Default);
        stream.Position = 0;
        return SKBitmap.Decode(stream);
    }

    private static bool HasNodePixel(SKBitmap bitmap, Point screen)
    {
        var node = new SKColor(0x98, 0xA6, 0xB8);
        var cx = (int)Math.Round(screen.X);
        var cy = (int)Math.Round(screen.Y);
        for (var y = cy - 2; y <= cy + 2; y++)
        {
            for (var x = cx - 2; x <= cx + 2; x++)
            {
                if (x < 0 || y < 0 || x >= bitmap.Width || y >= bitmap.Height)
                {
                    continue;
                }

                var pixel = bitmap.GetPixel(x, y);
                var distance = Math.Abs(pixel.Red - node.Red) +
                               Math.Abs(pixel.Green - node.Green) +
                               Math.Abs(pixel.Blue - node.Blue);
                if (distance < 48)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static RenderTargetBitmap RenderBitmap(MapControl map, int width, int height, double scaling)
    {
        var bitmap = new RenderTargetBitmap(new PixelSize((int)(width * scaling), (int)(height * scaling)));
        using var context = bitmap.CreateDrawingContext(true);
        using var transform = context.PushTransform(Matrix.CreateScale(scaling, scaling));
        map.Render(context);
        return bitmap;
    }
}
