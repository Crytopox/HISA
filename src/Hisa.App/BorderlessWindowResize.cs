using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;

namespace Hisa.App;

/// <summary>
/// Move and resize for windows that draw their own chrome (WindowDecorations="None"): edge grips tagged with a
/// <see cref="WindowEdge"/> name resize the window, a header drags it.
/// </summary>
internal sealed class BorderlessWindowResize
{
    private sealed record Gesture(WindowEdge Edge, Point PointerStart, PixelPoint WindowStart,
        Size WindowSize, double Scaling, Control Handle, IPointer Pointer);

    private readonly Window _window;
    private Gesture? _gesture;

    /// <summary>Raised when a resize ends, so the host can save its placement.</summary>
    public event Action? ResizeFinished;

    public BorderlessWindowResize(Window window)
    {
        _window = window;
        window.AddHandler(InputElement.PointerMovedEvent, OnPointerMoved, RoutingStrategies.Tunnel, handledEventsToo: true);
        window.AddHandler(InputElement.PointerReleasedEvent, OnPointerReleased, RoutingStrategies.Tunnel, handledEventsToo: true);
    }

    /// <summary>Makes a control a resize grip. Its <c>Tag</c> names the edge (North, SouthEast, ...).</summary>
    public void AddGrip(Control grip) => grip.PointerPressed += OnGripPressed;

    /// <summary>Makes a control drag the window, except where the press lands on a button inside it.</summary>
    public void AddDragArea(Control area) => area.PointerPressed += OnDragAreaPressed;

    public void Cancel()
    {
        if (_gesture is not { } gesture) return;
        _gesture = null;
        gesture.Handle.PointerCaptureLost -= OnCaptureLost;
        if (gesture.Pointer.Captured == gesture.Handle) gesture.Pointer.Capture(null);
        ResizeFinished?.Invoke();
    }

    private void OnDragAreaPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed &&
            e.Source is Visual visual && !visual.GetSelfAndVisualAncestors().OfType<Button>().Any())
        {
            _window.BeginMoveDrag(e);
            e.Handled = true;
        }
    }

    private void OnGripPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(_window).Properties.IsLeftButtonPressed || sender is not Control { Tag: string tag } handle ||
            !Enum.TryParse<WindowEdge>(tag, out var edge)) return;
        Cancel();
        _gesture = new(edge, ScreenPoint(e), _window.Position, _window.Bounds.Size, _window.RenderScaling, handle, e.Pointer);
        handle.PointerCaptureLost += OnCaptureLost;
        e.Pointer.Capture(handle);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_gesture is not { } resize || e.Pointer != resize.Pointer) return;
        var point = ScreenPoint(e);
        var dx = (point.X - resize.PointerStart.X) / resize.Scaling;
        var dy = (point.Y - resize.PointerStart.Y) / resize.Scaling;
        var west = resize.Edge is WindowEdge.West or WindowEdge.NorthWest or WindowEdge.SouthWest;
        var east = resize.Edge is WindowEdge.East or WindowEdge.NorthEast or WindowEdge.SouthEast;
        var north = resize.Edge is WindowEdge.North or WindowEdge.NorthEast or WindowEdge.NorthWest;
        var south = resize.Edge is WindowEdge.South or WindowEdge.SouthEast or WindowEdge.SouthWest;
        var width = Math.Max(_window.MinWidth, resize.WindowSize.Width + (west ? -dx : east ? dx : 0));
        var height = Math.Max(_window.MinHeight, resize.WindowSize.Height + (north ? -dy : south ? dy : 0));
        _window.Width = width;
        _window.Height = height;
        if (west || north)
        {
            _window.Position = new PixelPoint(
                resize.WindowStart.X + (west ? (int)Math.Round((resize.WindowSize.Width - width) * resize.Scaling) : 0),
                resize.WindowStart.Y + (north ? (int)Math.Round((resize.WindowSize.Height - height) * resize.Scaling) : 0));
        }
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_gesture is null || e.Pointer != _gesture.Pointer) return;
        Cancel();
        e.Handled = true;
    }

    private void OnCaptureLost(object? sender, PointerCaptureLostEventArgs e) => Cancel();

    private Point ScreenPoint(PointerEventArgs e)
    {
        var origin = _window.PointToScreen(default);
        var point = e.GetPosition(_window);
        // Keep fractional pixels across the client origin and scaled monitors.
        return new Point(origin.X + point.X * _window.RenderScaling, origin.Y + point.Y * _window.RenderScaling);
    }
}
