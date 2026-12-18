using Avalonia;
using Avalonia.Input;
using Avalonia.Media;

namespace Hisa.Rendering.Controls;

public sealed partial class MapControl
{
    private MapDrawing? _drawing;
    private IPointer? _drawingPointer;
    private readonly List<Point> _strokePoints = [];
    private double _strokeRadius;
    private double _strokeAspect;
    private bool _erased;
    private bool _erasing;
    private Color _strokeColor;

    public static readonly StyledProperty<double> DrawingSizeProperty =
        AvaloniaProperty.Register<MapControl, double>(nameof(DrawingSize), 4);
    public static readonly StyledProperty<bool> UseEraserProperty =
        AvaloniaProperty.Register<MapControl, bool>(nameof(UseEraser));
    private static readonly Pen IndicatorEdge = new(Brushes.Black, 3);
    private static readonly Pen IndicatorRing = new(Brushes.White, 1);

    public bool DrawingEnabled { get; private set; }
    public bool UseEraser
    {
        get => GetValue(UseEraserProperty);
        set => SetValue(UseEraserProperty, value);
    }
    public double DrawingSize
    {
        get => GetValue(DrawingSizeProperty);
        set => SetValue(DrawingSizeProperty, value);
    }
    public Color BrushColor { get; set; } = Colors.Red;
    public event EventHandler? DrawingChanged;

    public void SetDrawing(MapDrawing? drawing)
    {
        FinishStroke();
        _drawing = drawing;
        InvalidateOverlays();
    }

    public void EnableDrawing(bool enabled)
    {
        if (!enabled) FinishStroke();
        DrawingEnabled = enabled;
        Cursor = enabled ? new Cursor(StandardCursorType.Cross) : null;
        InvalidateOverlays();
    }

    public void ClearDrawing()
    {
        FinishStroke();
        if (_drawing is null) return;
        _drawing.Clear();
        DrawingChanged?.Invoke(this, EventArgs.Empty);
        InvalidateOverlays();
    }

    private void BeginStroke(IPointer pointer, Point screen)
    {
        if (_drawing is null || _drawingPointer != null || !TryScreenToWorld(screen, out var world)) return;
        var plot = GetPlotMetrics();
        _strokeAspect = plot.Height / plot.Width;
        _erasing = UseEraser;
        _strokeColor = BrushColor;
        _strokeRadius = DrawingSize / (2 * plot.Width * _zoom);
        _drawingPointer = pointer;
        pointer.Capture(this);
        ExtendStroke(world);
    }

    private void ExtendStroke(Point world)
    {
        if (_strokePoints.Count > 0 && _strokePoints[^1] == world) return;
        _strokePoints.Add(world);
        if (_erasing)
        {
            _erased |= _drawing!.Erase(MapDrawing.Footprint(_strokePoints, _strokeRadius, _strokeAspect));
            _strokePoints.Clear();
            _strokePoints.Add(world);
        }
        InvalidateOverlays();
    }

    private void FinishStroke()
    {
        if (_drawingPointer is not { } pointer) return;
        _drawingPointer = null;
        if (pointer.Captured == this) pointer.Capture(null);
        if (!_erasing)
            _drawing!.Paint(_strokeColor, MapDrawing.Footprint(_strokePoints, _strokeRadius, _strokeAspect));
        _strokePoints.Clear();
        if (!_erasing || _erased) DrawingChanged?.Invoke(this, EventArgs.Empty);
        _erased = false;
        InvalidateOverlays();
    }

    private void DrawAnnotations(DrawingContext context)
    {
        if (_drawing is null) return;
        var transform = GetWorldToScreenMatrix(GetPlotMetrics());
        using (context.PushTransform(transform))
            _drawing.Render(context);

        if (!DrawingEnabled) return;
        var radius = _drawingPointer is null ? DrawingSize / 2 : _strokeRadius * transform.M11;
        if (_drawingPointer is not null && !_erasing)
            DrawStrokePreview(context, transform, radius);

        if (!IsPointerOver || !new Rect(Bounds.Size).Contains(_lastPointerPosition)) return;
        context.DrawEllipse(null, IndicatorEdge, _lastPointerPosition, radius, radius);
        context.DrawEllipse(null, IndicatorRing, _lastPointerPosition, radius, radius);
    }

    private void DrawStrokePreview(DrawingContext context, Matrix transform, double radius)
    {
        var brush = new SolidColorBrush(_strokeColor);
        var pen = new Pen(brush, radius * 2, lineCap: PenLineCap.Round);
        var last = transform.Transform(_strokePoints[0]);
        context.DrawEllipse(brush, null, last, radius, radius);
        for (int i = 1; i < _strokePoints.Count; i++)
        {
            var next = transform.Transform(_strokePoints[i]);
            context.DrawLine(pen, last, next);
            last = next;
        }
    }
}
