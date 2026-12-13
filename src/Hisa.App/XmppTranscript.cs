using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Hisa.App;

/// <summary>
/// A Jabber transcript made of one <see cref="XmppLinkText"/> block per message, stacked vertically.
/// A new message adds one block and lays out only that block, instead of copying and laying out the whole
/// transcript as a single text document. Selection can still be dragged across messages and copied as one
/// piece of text. The document API (<see cref="Document"/>, <see cref="AppendDocument"/>,
/// <see cref="MessageBounds"/>) matches what a single <see cref="XmppLinkText"/> transcript offered.
/// </summary>
public sealed class XmppTranscript : StackPanel
{
    public static readonly StyledProperty<Thickness> PaddingProperty =
        AvaloniaProperty.Register<XmppTranscript, Thickness>(nameof(Padding));

    public static readonly StyledProperty<IBrush?> ForegroundProperty =
        AvaloniaProperty.Register<XmppTranscript, IBrush?>(nameof(Foreground));

    public static readonly StyledProperty<TextWrapping> TextWrappingProperty =
        AvaloniaProperty.Register<XmppTranscript, TextWrapping>(nameof(TextWrapping), TextWrapping.Wrap);

    public static readonly StyledProperty<FontFamily> FontFamilyProperty =
        AvaloniaProperty.Register<XmppTranscript, FontFamily>(nameof(FontFamily), FontFamily.Default);

    public static readonly StyledProperty<double> FontSizeProperty =
        AvaloniaProperty.Register<XmppTranscript, double>(nameof(FontSize), XmppLinkText.TranscriptBaseFontSize);

    private IReadOnlyList<XmppTranscriptRun>? _document;
    private bool _hideUnreadDivider;
    private XmppLinkText? _dragAnchor;
    private int _dragAnchorIndex;
    private IPointer? _dragPointer;
    private bool _applyingDrag;

    public XmppTranscript()
    {
        Focusable = true;
        AddHandler(PointerPressedEvent, OnBlockPointerPressed, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerMovedEvent, OnBlockPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(PointerReleasedEvent, (_, _) => EndDrag(), RoutingStrategies.Bubble, handledEventsToo: true);
        AddHandler(KeyDownEvent, OnTranscriptKeyDown, RoutingStrategies.Tunnel);
        AddHandler(LostFocusEvent, OnTranscriptLostFocus, RoutingStrategies.Bubble);
    }

    public Thickness Padding
    {
        get => GetValue(PaddingProperty);
        set => SetValue(PaddingProperty, value);
    }

    public IBrush? Foreground
    {
        get => GetValue(ForegroundProperty);
        set => SetValue(ForegroundProperty, value);
    }

    public TextWrapping TextWrapping
    {
        get => GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    public FontFamily FontFamily
    {
        get => GetValue(FontFamilyProperty);
        set => SetValue(FontFamilyProperty, value);
    }

    public double FontSize
    {
        get => GetValue(FontSizeProperty);
        set => SetValue(FontSizeProperty, value);
    }

    /// <summary>Font size the message text is laid out at (the blocks' own <c>FontSize</c> stays tiny).</summary>
    public double LayoutFontSize { get; set; }

    /// <summary>Raised when the selection in any message block changes, or a drag-selection ends.</summary>
    public event EventHandler? SelectionChanged;

    public event EventHandler<XmppLinkActivatedEventArgs> LinkActivated
    {
        add => AddHandler(XmppLinkText.LinkActivatedEvent, value);
        remove => RemoveHandler(XmppLinkText.LinkActivatedEvent, value);
    }

    public event EventHandler<RoutedEventArgs> SenderActivated
    {
        add => AddHandler(XmppLinkText.SenderActivatedEvent, value);
        remove => RemoveHandler(XmppLinkText.SenderActivatedEvent, value);
    }

    public event EventHandler<RoutedEventArgs> ActionActivated
    {
        add => AddHandler(XmppLinkText.ActionActivatedEvent, value);
        remove => RemoveHandler(XmppLinkText.ActionActivatedEvent, value);
    }

    /// <summary>All runs currently shown, in order. Setting it rebuilds every block.</summary>
    public IReadOnlyList<XmppTranscriptRun>? Document
    {
        get => _document;
        set
        {
            EndSelection();
            _document = value;
            Children.Clear();
            if (value is { Count: > 0 }) AddBlocks(value);
        }
    }

    internal IReadOnlyList<XmppLinkText> Blocks => Children.OfType<XmppLinkText>().ToArray();

    internal bool HideUnreadDivider
    {
        get => _hideUnreadDivider;
        set
        {
            if (_hideUnreadDivider == value) return;
            _hideUnreadDivider = value;
            foreach (var block in Children.OfType<XmppLinkText>()) block.HideUnreadDivider = value;
        }
    }

    internal bool IsSelecting => _dragPointer is not null || Children.OfType<XmppLinkText>().Any(block => block.IsSelecting);

    internal bool HasSelection => Children.OfType<XmppLinkText>().Any(HasBlockSelection);

    public string SelectedText => string.Join("\n", Children.OfType<XmppLinkText>()
        .Where(HasBlockSelection)
        .Select(block => block.SelectedText));

    /// <summary>Adds runs after the current ones as new blocks; existing blocks are not touched.</summary>
    internal void AppendDocument(IReadOnlyList<XmppTranscriptRun> extra)
    {
        if (_document is not { Count: > 0 } current)
        {
            Document = extra;
            return;
        }
        if (extra.Count == 0) return;
        var combined = new List<XmppTranscriptRun>(current.Count + extra.Count);
        combined.AddRange(current);
        combined.AddRange(extra);
        _document = combined;
        AddBlocks(extra);
    }

    /// <summary>Each message's band, in this control's coordinates (the blocks' padding included).</summary>
    public IReadOnlyList<(long Id, double Top, double Bottom)> MessageBounds()
    {
        var bounds = new List<(long Id, double Top, double Bottom)>();
        foreach (var block in Children.OfType<XmppLinkText>())
        {
            var offset = block.Bounds.Y;
            foreach (var (id, top, bottom) in block.MessageBounds())
                bounds.Add((id, top + offset, bottom + offset));
        }
        return bounds;
    }

    public void SelectAll()
    {
        foreach (var block in Children.OfType<XmppLinkText>()) block.SelectAll();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    public void ClearSelection()
    {
        foreach (var block in Children.OfType<XmppLinkText>()) block.ClearSelection();
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void EndSelection()
    {
        _dragPointer?.Capture(null);
        EndDrag();
        foreach (var block in Children.OfType<XmppLinkText>()) block.EndSelection();
    }

    public async void Copy()
    {
        var text = SelectedText;
        if (string.IsNullOrEmpty(text) || TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return;
        await clipboard.SetTextAsync(text);
    }

    /// <summary>
    /// Splits a transcript document into one run list per message. A date rule starts the block of the message
    /// it precedes, and each block's final line break is dropped because the next block starts a new line anyway.
    /// </summary>
    internal static List<List<XmppTranscriptRun>> SplitBlocks(IReadOnlyList<XmppTranscriptRun> runs)
    {
        var blocks = new List<List<XmppTranscriptRun>>();
        List<XmppTranscriptRun>? current = null;
        long currentId = 0;
        foreach (var run in runs)
        {
            if (current is null || (currentId != 0 && (run.DateRule || (run.MessageId != 0 && run.MessageId != currentId))))
            {
                current = [];
                blocks.Add(current);
                currentId = 0;
            }
            current.Add(run);
            if (run.MessageId != 0) currentId = run.MessageId;
        }

        foreach (var block in blocks)
        {
            var last = block[^1];
            if (!last.Text.EndsWith('\n') || block.Count == 1 && last.Text == "\n") continue;
            if (last.Text == "\n") block.RemoveAt(block.Count - 1);
            else block[^1] = last with { Text = last.Text[..^1] };
        }
        return blocks;
    }

    private void AddBlocks(IReadOnlyList<XmppTranscriptRun> runs)
    {
        foreach (var block in SplitBlocks(runs))
            Children.Add(CreateBlock(block));
    }

    private XmppLinkText CreateBlock(IReadOnlyList<XmppTranscriptRun> runs)
    {
        var block = new XmppLinkText
        {
            TextWrapping = TextWrapping,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch,
            Background = Brushes.Transparent,
            Padding = Padding,
            FontFamily = FontFamily,
            FontSize = FontSize,
            LayoutFontSize = LayoutFontSize,
            HideUnreadDivider = _hideUnreadDivider
        };
        if (Foreground is { } foreground) block.Foreground = foreground;
        // Set last: the runs are laid out with the font settings above.
        block.Document = runs;
        block.PropertyChanged += (_, change) =>
        {
            if (!_applyingDrag && (change.Property == SelectableTextBlock.SelectionStartProperty ||
                    change.Property == SelectableTextBlock.SelectionEndProperty))
                SelectionChanged?.Invoke(this, EventArgs.Empty);
        };
        block.PointerCaptureLost += (_, _) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        return block;
    }

    private static bool HasBlockSelection(XmppLinkText block) => block.SelectionStart != block.SelectionEnd;

    private XmppLinkText? BlockOf(object? source) =>
        source is Visual visual
            ? visual.GetSelfAndVisualAncestors().OfType<XmppLinkText>().FirstOrDefault(block => block.GetVisualParent() == this)
            : null;

    private void OnBlockPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (point.Properties.PointerUpdateKind != PointerUpdateKind.LeftButtonPressed) return;
        var block = BlockOf(e.Source);
        // A new press (not a Shift-extend) starts a new selection: drop what other blocks had selected.
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Shift))
        {
            _applyingDrag = true;
            try
            {
                foreach (var other in Children.OfType<XmppLinkText>())
                    if (other != block && HasBlockSelection(other)) other.ClearSelection();
            }
            finally { _applyingDrag = false; }
        }
        // The block has already handled the press and placed its caret; a drag may extend from here.
        if (block is not null && e.Pointer.Captured == block)
        {
            _dragAnchor = block;
            _dragAnchorIndex = block.SelectionStart;
            _dragPointer = e.Pointer;
        }
    }

    private void OnBlockPointerMoved(object? sender, PointerEventArgs e)
    {
        if (_dragAnchor is not { } anchor || !ReferenceEquals(e.Pointer, _dragPointer)) return;
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            EndDrag();
            return;
        }

        var blocks = Children.OfType<XmppLinkText>().ToList();
        var anchorIndex = blocks.IndexOf(anchor);
        if (anchorIndex < 0)
        {
            EndDrag();
            return;
        }
        var position = e.GetPosition(this);
        var targetIndex = TargetBlockIndex(blocks, position.Y);
        _applyingDrag = true;
        try
        {
            for (var index = 0; index < blocks.Count; index++)
            {
                var block = blocks[index];
                var length = block.ContentLength;
                if (index == anchorIndex)
                {
                    // Within the anchor block the block's own selection handling is already right.
                    if (targetIndex != anchorIndex)
                        SetSelection(block, _dragAnchorIndex, targetIndex > anchorIndex ? length : 0);
                }
                else if (index == targetIndex)
                {
                    var hit = block.TextPositionAt(e.GetPosition(block));
                    SetSelection(block, targetIndex > anchorIndex ? 0 : length, hit);
                }
                else if (index > Math.Min(anchorIndex, targetIndex) && index < Math.Max(anchorIndex, targetIndex))
                    SetSelection(block, 0, length);
                else if (HasBlockSelection(block))
                    SetSelection(block, 0, 0);
            }
        }
        finally { _applyingDrag = false; }
        SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private static int TargetBlockIndex(List<XmppLinkText> blocks, double y)
    {
        if (blocks.Count == 0) return -1;
        for (var index = 0; index < blocks.Count; index++)
            if (y < blocks[index].Bounds.Bottom) return index;
        return blocks.Count - 1;
    }

    private static void SetSelection(XmppLinkText block, int start, int end)
    {
        if (block.SelectionStart != start) block.SelectionStart = start;
        if (block.SelectionEnd != end) block.SelectionEnd = end;
    }

    private void EndDrag()
    {
        var wasDragging = _dragPointer is not null;
        _dragAnchor = null;
        _dragPointer = null;
        if (wasDragging) SelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    private void OnTranscriptKeyDown(object? sender, KeyEventArgs e)
    {
        var keymap = TopLevel.GetTopLevel(this)?.PlatformSettings?.HotkeyConfiguration;
        var selected = Children.OfType<XmppLinkText>().Count(HasBlockSelection);
        if (keymap?.Copy.Any(gesture => gesture.Matches(e)) == true && selected > 1)
        {
            Copy();
            e.Handled = true;
        }
        else if (keymap?.SelectAll.Any(gesture => gesture.Matches(e)) == true)
        {
            SelectAll();
            e.Handled = true;
        }
    }

    private void OnTranscriptLostFocus(object? sender, RoutedEventArgs e)
    {
        // A block clears its own selection when it loses focus; a selection spanning several blocks
        // must go too once focus has left the transcript. Checked after the focus change settles, so
        // focus moving between blocks (or onto the transcript itself) keeps it.
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsKeyboardFocusWithin && HasSelection) ClearSelection();
        });
    }

    /// <summary>
    /// Clears the transcript's selection when a click lands anywhere other than on selected text, the way a
    /// single text block clears its own selection.
    /// </summary>
    internal bool ClearSelectionOnOutsideClick(PointerPressedEventArgs e)
    {
        if (!HasSelection) return false;
        if (BlockOf(e.Source) is { } block && HasBlockSelection(block) && block.HitsSelection(e.GetPosition(block)))
            return false;
        ClearSelection();
        return true;
    }
}
