using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Hisa.Core.Models;
using Hisa.Rendering.Controls;
using NetTopologySuite.IO;

namespace Hisa.Rendering.Tests;

public sealed class MapDrawingTests
{
    [Fact]
    public void EraseAcrossRoutePreservesBothEndsAndGapAfterReload()
    {
        var drawing = new MapDrawing([]);
        drawing.Paint(Colors.Blue, MapDrawing.Footprint([new(0.1, 0.5), new(0.9, 0.5)], 0.02, 1));
        drawing.Erase(MapDrawing.Footprint([new(0.5, 0.1), new(0.5, 0.9)], 0.05, 1));
        var json = JsonSerializer.Serialize(drawing.Save());
        var restored = new MapDrawing(JsonSerializer.Deserialize<SavedStroke[]>(json)!);
        var stroke = Assert.Single(restored.Save());
        Assert.Equal(Colors.Blue.ToUInt32(), stroke.Color);
        var outline = new WKBReader().Read(stroke.Outline);
        Assert.Equal(2, outline.NumGeometries);
        var ends = Enumerable.Range(0, 2).Select(i => outline.GetGeometryN(i).EnvelopeInternal)
            .OrderBy(b => b.MinX).ToArray();
        Assert.Equal(0.45, ends[0].MaxX, 6);
        Assert.Equal(0.55, ends[1].MinX, 6);
    }

    [AvaloniaFact]
    public void DrawingOverNodeScalesWithCameraAndClearOnlyAffectsCurrentMap()
    {
        var map = new MapControl
        {
            Graph = new MapGraph { Nodes = [new MapNode { Id = 1, Name = "A", X = .5, Y = .5 }], Links = [] },
            ViewMode = MapViewMode.Region, StretchToWindow = true, DrawingSize = 7
        };
        var window = new Window { Width = 800, Height = 600, Content = map };
        try
        {
            window.Show();
            var drawing = new MapDrawing([]);
            map.SetDrawing(drawing);
            map.EnableDrawing(true);
            using var image = new RenderTargetBitmap(new(800, 600));
            image.Render(map);
            var center = map.WorldToScreen(new Point(.5, .5));
            window.MouseDown(center, MouseButton.Left);
            window.MouseMove(center + new Vector(50, 0));
            window.MouseUp(center + new Vector(100, 0), MouseButton.Left);
            Assert.Null(map.SelectedNodeId);
            var saved = Assert.Single(drawing.Save());
            var bounds = new WKBReader().Read(saved.Outline).EnvelopeInternal;
            var camera = map.GetViewportState();
            map.SetViewportState(new() { Zoom = camera.Zoom * 2, PanOffsetX = 15, PanOffsetY = 20 });
            image.Render(map);
            var top = map.WorldToScreen(new Point(.5, bounds.MinY));
            var bottom = map.WorldToScreen(new Point(.5, bounds.MaxY));
            Assert.Equal(14, bottom.Y - top.Y, 5);
            Assert.Equal(map.WorldToScreen(new Point(.5, .5)).Y, (top.Y + bottom.Y) / 2, 5);
            map.UseEraser = true;
            map.DrawingSize = 24;
            var middle = map.WorldToScreen(new Point(.5, .5)) + new Vector(100, 0);
            window.MouseDown(middle, MouseButton.Left);
            window.MouseMove(middle + new Vector(1, 0));
            window.MouseUp(middle + new Vector(2, 0), MouseButton.Left);
            var erased = new WKBReader().Read(Assert.Single(drawing.Save()).Outline);
            Assert.Equal(2, erased.NumGeometries);
            // The eraser ends two pixels to the right of the initial press.
            Assert.True(map.TryScreenToWorld(middle + new Vector(13, 0), out var inside));
            Assert.True(map.TryScreenToWorld(middle + new Vector(15, 0), out var outside));
            Assert.False(erased.Covers(new NetTopologySuite.Geometries.Point(inside.X, inside.Y)));
            Assert.True(erased.Covers(new NetTopologySuite.Geometries.Point(outside.X, outside.Y)));
            var other = new MapDrawing([saved]);
            map.SetDrawing(other);
            map.ClearDrawing();
            Assert.Empty(other.Save());
            Assert.Single(drawing.Save());
        }
        finally { window.Close(); }
    }
}
