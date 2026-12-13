using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.VisualTree;
using System.Linq;

namespace Hisa.App;

/// <summary>
/// The map's bottom bar. Its sides are sized to their content, so they don't see how much room the bar has: this grid
/// does. When the row doesn't fit, it turns <see cref="IsCompact"/> on (the server status drops its status word) and
/// lays out again; once the full row fits again, it turns it off.
/// </summary>
public sealed class NavbarGrid : Grid
{
    public static readonly StyledProperty<bool> IsCompactProperty = AvaloniaProperty.Register<NavbarGrid, bool>(nameof(IsCompact));

    /// <summary>Width the compact form saves, measured when it was turned on; tells whether the full row fits again.</summary>
    private double _compactSaving;

    public bool IsCompact
    {
        get => GetValue(IsCompactProperty);
        private set => SetValue(IsCompactProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        var desired = base.MeasureOverride(availableSize);
        if (double.IsInfinity(availableSize.Width)) return desired;

        var needed = Needed();
        if (!IsCompact && needed > availableSize.Width)
        {
            desired = GoCompact(availableSize, needed);
        }
        else if (IsCompact && needed + _compactSaving <= availableSize.Width)
        {
            IsCompact = false;
            desired = Remeasure(availableSize);
            // The full row grew meanwhile (e.g. a longer status): stay compact.
            if (Needed() is var full && full > availableSize.Width) desired = GoCompact(availableSize, full);
        }

        return desired;
    }

    private Size GoCompact(Size availableSize, double fullWidth)
    {
        IsCompact = true;
        var desired = Remeasure(availableSize);
        _compactSaving = Math.Max(0, fullWidth - Needed());
        return desired;
    }

    /// <summary>
    /// Measures again after the compact switch. Showing or hiding a control only invalidates its own parent, and the
    /// panels above it would hand back their earlier size within this pass: invalidate the bar's controls first.
    /// </summary>
    private Size Remeasure(Size availableSize)
    {
        foreach (var control in this.GetVisualDescendants().OfType<Layoutable>()) control.InvalidateMeasure();
        return base.MeasureOverride(availableSize);
    }

    /// <summary>Width the content-sized columns ask for: what must fit for nothing to be pushed off the bar.</summary>
    private double Needed()
    {
        var widths = new double[Math.Max(1, ColumnDefinitions.Count)];
        foreach (var child in Children)
        {
            if (!child.IsVisible) continue;
            var column = Math.Clamp(GetColumn(child), 0, widths.Length - 1);
            if (ColumnDefinitions.Count > 0 && !ColumnDefinitions[column].Width.IsAuto) continue;
            widths[column] = Math.Max(widths[column], child.DesiredSize.Width);
        }

        return widths.Sum();
    }
}
