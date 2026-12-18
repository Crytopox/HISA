using System.Diagnostics;
using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Hisa.Core.Models;
using Hisa.Core.Theming;
using Hisa.Rendering.Controls;

namespace Hisa.Rendering.Tests;

public sealed class UniverseRenderingProfileTests(ITestOutputHelper output)
{
    // Run with HISA_PROFILE_UNIVERSE=1. The node and link counts match the bundled SDE.
    [AvaloniaFact]
    [Trait("Category", "ManualPerformance")]
    public async Task ProfileFullSizeUniverse()
    {
        if (Environment.GetEnvironmentVariable("HISA_PROFILE_UNIVERSE") != "1")
        {
            return;
        }

        var graph = CreateFullSizeGraph();
        var theme = Environment.GetEnvironmentVariable("HISA_PROFILE_THEME") ?? ThemeCatalog.Dark;
        var appearance = new MapControl.MapRenderTheme(ThemeCatalog.Resolve(ThemeCatalog.BuiltIn(theme)));
        foreach (var scaling in new[] { 1.0, 2.0 })
        foreach (var zoom in new[] { 1.0, 12.0 })
        foreach (var background in new[] { MapNodeColorMode.None, MapNodeColorMode.Security })
        {
            var map = new MapControl
            {
                Appearance = appearance,
                Graph = graph,
                ViewMode = MapViewMode.Universe,
                NodeBackgroundColorMode = background,
                EnableLinkAnimations = true,
                EnableIntelRingAnimations = true,
                IntelHostileScoresByNodeId = graph.Nodes
                    .Where((_, index) => index % 17 == 0)
                    .ToDictionary(node => node.Id, _ => 3),
                ShowIndicatorSecurityStatus = true,
                SelectedNodeId = 1,
                UniverseRenderScalingOverride = scaling
            };
            map.Measure(new Size(1280, 720));
            map.Arrange(new Rect(0, 0, 1280, 720));
            map.ZoomBy(zoom);
            using var pointer = new Pointer(1, PointerType.Mouse, true);
            var properties = new PointerPointProperties(RawInputModifiers.None, PointerUpdateKind.Other);
            using var target = new RenderTargetBitmap(
                new PixelSize((int)(1280 * scaling), (int)(720 * scaling)));
            void Draw()
            {
                using var context = target.CreateDrawingContext(true);
                using var deviceScale = context.PushTransform(Matrix.CreateScale(scaling, scaling));
                map.Render(context);
            }

            var watch = Stopwatch.StartNew();
            Draw();
            var firstFrame = watch.ElapsedMilliseconds;
            if (background != MapNodeColorMode.None)
            {
                Assert.True(SpinWait.SpinUntil(() =>
                {
                    Dispatcher.UIThread.RunJobs();
                    return map.HasVoronoiGeometry;
                }, TimeSpan.FromMinutes(2)), "The full-size background geometry did not load.");
                Draw();
            }

            async Task SettleTiles()
            {
                await Task.Delay(180);
                for (var i = 0; i < 100 && map.UniverseBakeTimerActive; i++)
                {
                    map.OnUniverseIdleBakeTick();
                }
            }

            watch.Restart();
            await SettleTiles();
            var tileBuild = watch.ElapsedMilliseconds;
            var builtTiles = map.UniverseCachedTileCount;
            var cachedMiB = map.UniverseCachedBitmapBytes / (1024.0 * 1024.0);

            string ProfileZoom(double delta)
            {
                var frames = new double[12];
                var anchor = new Point(640, 360);
                var startZoom = map.GetViewportState().Zoom;
                for (var i = 0; i < frames.Length; i++)
                {
                    var start = Stopwatch.GetTimestamp();
                    // Measure one routed wheel event and one frame, without pumping the headless compositor.
                    map.RaiseEvent(new PointerWheelEventArgs(
                        map, pointer, map, anchor, (ulong)Environment.TickCount64, properties, KeyModifiers.None, new Vector(0, delta)));
                    Draw();
                    frames[i] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                }

                Assert.True(delta > 0 ? map.GetViewportState().Zoom > startZoom : map.GetViewportState().Zoom < startZoom);
                Array.Sort(frames);
                var median = (frames[frames.Length / 2 - 1] + frames[frames.Length / 2]) / 2;
                var p95 = frames[(int)Math.Ceiling(frames.Length * 0.95) - 1];
                return $"median={median:0.00}ms/p95={p95:0.00}ms";
            }

            var zoomIn = ProfileZoom(1);
            await SettleTiles();
            var zoomOut = ProfileZoom(-1);
            await SettleTiles();

            watch.Restart();
            var panFrames = new List<long>();
            for (var i = 0; i < 60; i++)
            {
                var frameStart = watch.ElapsedMilliseconds;
                map.PanBy(20, 5);
                Draw();
                if (map.UniverseBakeTimerActive)
                {
                    map.OnUniverseIdleBakeTick();
                }
                panFrames.Add(watch.ElapsedMilliseconds - frameStart);
            }
            var longPan = watch.ElapsedMilliseconds;
            panFrames.Sort();
            var panP95 = panFrames[(int)Math.Floor((panFrames.Count - 1) * 0.95)];
            var panFallbacks = map.UniverseBaseFallbackCount;

            await SettleTiles();
            watch.Restart();
            var buildsBeforeIdle = map.UniverseTileBuildCount;
            for (var i = 0; i < 30; i++)
            {
                Draw();
            }
            var animatedFrames = watch.ElapsedMilliseconds;
            output.WriteLine(
                $"theme={theme} scale={scaling} zoom={zoom} background={background}: first={firstFrame}ms, " +
                $"tiles={builtTiles}/{tileBuild}ms/{cachedMiB:0.0}MiB, pan60={longPan}ms/p95={panP95}ms, " +
                $"zoom in {zoomIn}, zoom out {zoomOut}, overlay30={animatedFrames}ms, " +
                $"pan fallback draws={panFallbacks}, idle tile builds={map.UniverseTileBuildCount - buildsBeforeIdle}, " +
                $"timer active={map.UniverseBakeTimerActive}");
        }
    }

    private static MapGraph CreateFullSizeGraph()
    {
        const int nodeCount = 8490;
        const int linkCount = 13970;
        const int columns = 100;
        const int rows = 85;
        var random = new Random(34931);
        var nodes = new List<MapNode>(nodeCount);
        for (var i = 0; i < nodeCount; i++)
        {
            nodes.Add(new MapNode
            {
                Id = i + 1,
                Name = $"System {i + 1}",
                X = ((i % columns) + random.NextDouble() * 0.3) / columns,
                Y = ((i / columns) + random.NextDouble() * 0.3) / rows,
                Security = random.NextDouble(),
                RegionId = i % 70,
                ConstellationId = i % 650
            });
        }

        var links = new List<MapLink>(linkCount);
        for (var i = 0; i < nodeCount; i++)
        {
            if (i % columns < columns - 1 && i + 1 < nodeCount)
            {
                links.Add(new MapLink { FromId = i + 1, ToId = i + 2 });
            }
        }
        for (var i = 0; i + columns < nodeCount && links.Count < linkCount; i++)
        {
            links.Add(new MapLink { FromId = i + 1, ToId = i + columns + 1 });
        }

        return new MapGraph { Nodes = nodes, Links = links };
    }
}
