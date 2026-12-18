using Avalonia;
using Avalonia.Media;
using NetTopologySuite.Geometries;
using NetTopologySuite.Geometries.Utilities;
using NetTopologySuite.IO;
using Geometry = NetTopologySuite.Geometries.Geometry;
using Point = Avalonia.Point;

namespace Hisa.Rendering.Controls;

// Store filled outlines so a partial erase can leave holes as well as split strokes.
public sealed record SavedStroke(uint Color, byte[] Outline);

public sealed class MapDrawing
{
    private sealed class Stroke(Color color, Geometry outline)
    {
        public Geometry Outline { get; } = outline;
        public SolidColorBrush Brush { get; } = new(color);
        public StreamGeometry Path => _path ??= BuildPath(Outline);
        private StreamGeometry? _path;
    }

    private readonly List<Stroke> _strokes = [];

    public MapDrawing(IEnumerable<SavedStroke> saved)
    {
        var reader = new WKBReader();
        foreach (var stroke in saved)
        {
            var shape = reader.Read(stroke.Outline);
            if (shape is not (Polygon or MultiPolygon) || shape.IsEmpty || !shape.IsValid)
                throw new InvalidDataException("Invalid drawing outline.");
            _strokes.Add(new Stroke(Color.FromUInt32(stroke.Color), shape));
        }
    }

    public SavedStroke[] Save() => _strokes.Select(s =>
        new SavedStroke(s.Brush.Color.ToUInt32(), s.Outline.AsBinary())).ToArray();

    internal void Clear() => _strokes.Clear();

    // Buffer in display units, then normalize both axes independently for stretched maps.
    internal static Geometry Footprint(List<Point> points, double radius, double aspect)
    {
        var coordinates = points.Select(p => new Coordinate(p.X, p.Y * aspect)).ToArray();
        Geometry line = coordinates.Length == 1
            ? new NetTopologySuite.Geometries.Point(coordinates[0])
            : new LineString(coordinates);
        var area = line.Buffer(radius, 6);
        return aspect == 1 ? area : AffineTransformation.ScaleInstance(1, 1 / aspect).Transform(area);
    }

    internal void Paint(Color color, Geometry area) => _strokes.Add(new Stroke(color, area));

    internal bool Erase(Geometry area)
    {
        var changed = false;
        for (int i = _strokes.Count - 1; i >= 0; i--)
        {
            var stroke = _strokes[i];
            if (!stroke.Outline.EnvelopeInternal.Intersects(area.EnvelopeInternal)) continue;
            var result = stroke.Outline.Difference(area);
            if (result.IsEmpty) _strokes.RemoveAt(i);
            else _strokes[i] = new Stroke(stroke.Brush.Color, result);
            changed = true;
        }
        return changed;
    }

    internal void Render(DrawingContext context)
    {
        foreach (var stroke in _strokes)
            context.DrawGeometry(stroke.Brush, null, stroke.Path);
    }

    private static StreamGeometry BuildPath(Geometry area)
    {
        var path = new StreamGeometry();
        using var ctx = path.Open();
        ctx.SetFillRule(FillRule.EvenOdd);
        for (int i = 0; i < area.NumGeometries; i++)
        {
            var polygon = (Polygon)area.GetGeometryN(i);
            AddRing(polygon.ExteriorRing);
            for (int j = 0; j < polygon.NumInteriorRings; j++) AddRing(polygon.GetInteriorRingN(j));
        }
        return path;

        void AddRing(LineString ring)
        {
            var coords = ring.CoordinateSequence;
            ctx.BeginFigure(new Point(coords.GetX(0), coords.GetY(0)), true);
            for (int i = 1; i < coords.Count - 1; i++)
                ctx.LineTo(new Point(coords.GetX(i), coords.GetY(i)));
            ctx.EndFigure(true);
        }
    }
}
