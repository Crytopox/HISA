using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Hisa.App;

/// <summary>
/// Message box sizing. By default the box grows with its text up to a few lines; dragging the grip (or the
/// expand button) gives it a fixed height. The transcript above keeps its newest lines in view.
/// </summary>
public partial class XmppWindow
{
    private const double ComposeAutoMaxHeight = 100;
    /// <summary>Height of one input line; the send and expand buttons stay centred on the bottom line.</summary>
    private const double ComposeRowHeight = 32;
    /// <summary>Dragging below this snaps back to the auto-growing box.</summary>
    private const double ComposeSnapToAutoHeight = 46;
    private const double ComposeMinFixedHeight = 56;
    private const double ComposeDefaultExpandedHeight = 160;
    /// <summary>Space always left for messages above the box.</summary>
    private const double TranscriptMinVisibleHeight = 90;
    private double? _composeHeight;
    private double? _splitComposeHeight;
    private double? _composeLastExpanded;
    private double? _splitComposeLastExpanded;

    private void InitializeComposeSizing()
    {
        // Growing the box shrinks the transcript viewport; keep the bottom pinned so nothing slides behind it.
        TranscriptScroll.ScrollChanged += (_, args) => PinTranscriptBottom(TranscriptScroll, args);
        SplitTranscriptScroll.ScrollChanged += (_, args) => PinTranscriptBottom(SplitTranscriptScroll, args);
        // Window or pane resizes can leave a fixed height taller than allowed.
        if (ComposeArea.Parent is Control mainHost) mainHost.SizeChanged += (_, _) => ReclampCompose(split: false);
        SplitPane.SizeChanged += (_, _) => ReclampCompose(split: true);
        UpdateComposeExpandButton(false);
        UpdateComposeExpandButton(true);
    }

    private static void PinTranscriptBottom(ScrollViewer scroll, ScrollChangedEventArgs args)
    {
        // Only a pure viewport shrink (no content change, no user scroll): shift by the lost height.
        if (args.ViewportDelta.Y >= 0 || args.ExtentDelta.Y != 0 || args.OffsetDelta.Y != 0) return;
        var max = Math.Max(0, scroll.Extent.Height - scroll.Viewport.Height);
        var target = Math.Min(max, scroll.Offset.Y - args.ViewportDelta.Y);
        if (target > scroll.Offset.Y) scroll.Offset = new Vector(scroll.Offset.X, target);
    }

    private void OnComposeGripPressed(object? sender, PointerPressedEventArgs args)
    {
        if (sender is not Border grip || !args.GetCurrentPoint(grip).Properties.IsLeftButtonPressed ||
            args.ClickCount > 1) return;
        var split = ReferenceEquals(grip, SplitComposeGrip);
        var box = split ? SplitCompose : Compose;
        var startY = args.GetPosition(this).Y;
        var startHeight = box.Bounds.Height;
        var pointer = args.Pointer;
        args.Handled = true;
        pointer.Capture(grip);
        grip.Classes.Add("dragging");
        ToolTip.SetIsOpen(grip, false);

        void Moved(object? s, PointerEventArgs e)
        {
            if (e.Pointer != pointer) return;
            // Dragging up grows the box; dragging back near one line snaps to the auto size.
            var wanted = startHeight + (startY - e.GetPosition(this).Y);
            SetComposeHeight(split, wanted < ComposeSnapToAutoHeight ? null : wanted, save: false);
            e.Handled = true;
        }

        void Done()
        {
            grip.PointerMoved -= Moved;
            grip.PointerReleased -= Released;
            grip.PointerCaptureLost -= Lost;
            grip.Classes.Remove("dragging");
            if (pointer.Captured == grip) pointer.Capture(null);
            QueueWorkspaceSave();
        }

        void Released(object? s, PointerReleasedEventArgs e)
        {
            if (e.Pointer != pointer) return;
            e.Handled = true;
            Done();
        }

        void Lost(object? s, PointerCaptureLostEventArgs e) => Done();

        grip.PointerMoved += Moved;
        grip.PointerReleased += Released;
        grip.PointerCaptureLost += Lost;
    }

    private void OnComposeGripDoubleTapped(object? sender, TappedEventArgs args)
    {
        args.Handled = true;
        var split = ReferenceEquals(sender, SplitComposeGrip);
        SetComposeHeight(split, null, save: true);
        (split ? SplitCompose : Compose).Focus();
    }

    private void ToggleComposeExpanded(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        var split = ReferenceEquals(sender, SplitComposeExpandButton);
        var current = split ? _splitComposeHeight : _composeHeight;
        if (current is null)
        {
            var last = split ? _splitComposeLastExpanded : _composeLastExpanded;
            SetComposeHeight(split, last ?? Math.Max(ComposeDefaultExpandedHeight, ComposeMaxHeight(split) * 0.4),
                save: true);
        }
        else
            SetComposeHeight(split, null, save: true);
        var box = split ? SplitCompose : Compose;
        box.Focus();
        box.CaretIndex = box.Text?.Length ?? 0;
    }

    private double ComposeMaxHeight(bool split)
    {
        // The box shares its pane with the transcript (and the topic / tab strip in the split pane).
        var host = split ? (Control)SplitPane : ComposeArea.Parent as Control;
        var area = split ? (Control)SplitComposeArea : ComposeArea;
        var box = split ? SplitCompose : Compose;
        if (host is null || host.Bounds.Height <= 0) return 600;
        var chrome = Math.Max(0, area.Bounds.Height - box.Bounds.Height);
        var others = split ? host.Bounds.Height - SplitTranscriptScroll.Bounds.Height - area.Bounds.Height : 0;
        var available = host.Bounds.Height - Math.Max(0, others) - chrome - TranscriptMinVisibleHeight;
        return Math.Max(ComposeMinFixedHeight, available);
    }

    private void ReclampCompose(bool split)
    {
        if ((split ? _splitComposeHeight : _composeHeight) is not { } height) return;
        var max = ComposeMaxHeight(split);
        if (height > max + 0.5) ApplyComposeHeight(split, max);
    }

    private void SetComposeHeight(bool split, double? height, bool save)
    {
        double? value = height is { } h && double.IsFinite(h)
            ? Math.Round(Math.Clamp(h, ComposeMinFixedHeight, ComposeMaxHeight(split)))
            : null;
        if (split) _splitComposeHeight = value;
        else _composeHeight = value;
        if (value is { } expanded)
        {
            if (split) _splitComposeLastExpanded = expanded;
            else _composeLastExpanded = expanded;
        }
        ApplyComposeHeight(split, value);
        UpdateComposeExpandButton(split);
        if (save) QueueWorkspaceSave();
    }

    /// <summary>Applies a height without changing the remembered preference (used when the window shrinks).</summary>
    private void ApplyComposeHeight(bool split, double? height)
    {
        var box = split ? SplitCompose : Compose;
        if (height is { } fixedHeight)
        {
            box.MaxHeight = double.PositiveInfinity;
            box.Height = fixedHeight;
        }
        else
        {
            box.Height = double.NaN;
            box.MaxHeight = ComposeAutoMaxHeight;
        }
    }

    private void UpdateComposeExpandButton(bool split)
    {
        var expanded = (split ? _splitComposeHeight : _composeHeight) is not null;
        var button = split ? SplitComposeExpandButton : ComposeExpandButton;
        var icon = split ? SplitComposeExpandIcon : ComposeExpandIcon;
        if (this.TryFindResource(expanded ? "IconExpandDown" : "IconExpandUp", out var geometry) &&
            geometry is Geometry data)
            icon.Data = data;
        var tip = expanded ? "Shrink message box" : "Expand message box";
        ToolTip.SetTip(button, tip);
        Avalonia.Automation.AutomationProperties.SetName(button, tip);
    }

    private static double? NormalizeSavedComposeHeight(double? height) =>
        height is { } h && double.IsFinite(h) && h >= ComposeMinFixedHeight ? Math.Min(h, 2000) : null;
}
