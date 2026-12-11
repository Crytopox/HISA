using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;

namespace Hisa.App;

/// <summary>The Threat Tracker list. Hosted docked in the main window or inside <see cref="ThreatTrackerWindow"/>.</summary>
public partial class ThreatTrackerPanel : UserControl
{
    public static readonly StyledProperty<bool> IsFloatingProperty =
        AvaloniaProperty.Register<ThreatTrackerPanel, bool>(nameof(IsFloating));

    private ThreatTrackerViewModel? _subscribed;

    public ThreatTrackerPanel()
    {
        InitializeComponent();
        UpdateDockButton();
        DataContextChanged += (_, _) =>
        {
            if (_subscribed is not null) _subscribed.RowFocusRequested -= OnRowFocusRequested;
            _subscribed = DataContext as ThreatTrackerViewModel;
            if (_subscribed is not null) _subscribed.RowFocusRequested += OnRowFocusRequested;
        };
    }

    private void OnRowFocusRequested(object? sender, ThreatTrackerRow row) =>
        Avalonia.Threading.Dispatcher.UIThread.Post(() => PilotList.ScrollIntoView(row));

    private void OnMemberChipClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatMemberChip chip) _subscribed?.FocusPilot(chip.Name);
        e.Handled = true;
    }

    /// <summary>Raised when the user asks to dock (true) or pop out (false).</summary>
    public event Action<bool>? DockRequested;
    public event Action? HideRequested;

    public bool IsFloating
    {
        get => GetValue(IsFloatingProperty);
        set => SetValue(IsFloatingProperty, value);
    }

    /// <summary>The header area, so a floating host can use it as a drag handle.</summary>
    public Control Header => HeaderBar;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsFloatingProperty) UpdateDockButton();
    }

    private void UpdateDockButton()
    {
        if (DockButton is null) return;
        DockButton.Content = IsFloating ? "⇲" : "⇱";
        ToolTip.SetTip(DockButton, IsFloating ? "Dock to the left of the map" : "Pop out into its own window");
        TopmostToggle.IsVisible = IsFloating;
    }

    private void OnDockToggleClicked(object? sender, RoutedEventArgs e) => DockRequested?.Invoke(IsFloating);

    private void OnHideClicked(object? sender, RoutedEventArgs e) => HideRequested?.Invoke();

    private void OnRowHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerRow row && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            row.IsExpanded = !row.IsExpanded;
            e.Handled = true;
        }
    }

    private void OnShowSystemClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerRow row) row.NavigateToSystem();
        e.Handled = true;
    }

    private void OnWatchlistClicked(object? sender, RoutedEventArgs e) => (DataContext as ThreatTrackerViewModel)?.OpenWatchlistEditor();

    private void OnRowWatchPriorityClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerRow row) row.AddToWatchlist();
    }

    private void OnRowWatchRemoveClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerRow row) row.RemoveFromWatchlist();
    }

    private void OnRowWatchIgnoreClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerRow row) row.IgnoreName();
    }

    private void OnTrailClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerRow row) row.ToggleTrail();
    }

    private void OnGroupHeaderPressed(object? sender, PointerPressedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerGroupRow row && e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            row.IsExpanded = !row.IsExpanded;
            e.Handled = true;
        }
    }

    private void OnGroupShowSystemClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerGroupRow row) row.NavigateToSystem();
        e.Handled = true;
    }

    private void OnGroupTrailClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerGroupRow row) row.ToggleTrail();
    }

    private void OnPreviousLostClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerGroupRow row) row.IsPreviousLostShown = !row.IsPreviousLostShown;
    }

    private void OnZkillClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerRow { CharacterId: { } id }) OpenZkill(id);
    }

    /// <summary>Portrait click: the pilot's zKillboard (a solo group row opens its one pilot).</summary>
    private void OnPortraitPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        var id = (sender as Control)?.DataContext switch
        {
            ThreatTrackerRow row => row.CharacterId,
            ThreatTrackerGroupRow group => group.PilotRow?.CharacterId,
            _ => null
        };
        if (id is not > 0) return;
        OpenZkill(id.Value);
        e.Handled = true; // don't also expand the row
    }

    private void OnGroupLeaderZkillClicked(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ThreatTrackerGroupRow { LeaderCharacterId: { } id }) OpenZkill(id);
    }

    private static void OpenZkill(long characterId)
    {
        try { Process.Start(new ProcessStartInfo($"https://zkillboard.com/character/{characterId}/") { UseShellExecute = true }); }
        catch (Exception) { }
    }
}
