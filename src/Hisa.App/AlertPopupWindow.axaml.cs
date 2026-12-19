using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia;
using Avalonia.Media;
using Hisa.App.Services;
using Hisa.App.ViewModels;
using Hisa.Services.Xmpp;
using System.Diagnostics;

namespace Hisa.App;

public partial class AlertPopupWindow : Window
{
    private bool _isDragModeEnabled;
    private bool _capturePlacementDrag;
    internal XmppClientService? XmppClient { get; set; }

    public bool IsDragModeEnabled
    {
        get => _isDragModeEnabled;
        set
        {
            if (_isDragModeEnabled == value)
            {
                return;
            }

            _isDragModeEnabled = value;
            _capturePlacementDrag = false;
            ApplyDragModeVisuals();
        }
    }
    public event EventHandler<PixelPoint>? DragPositionCommitted;
    public event Action<long>? SystemNavigationRequested;

    public AlertPopupWindow()
    {
        InitializeComponent();
        PositionChanged += OnWindowPositionChanged;
        LayoutUpdated += UpdateOverflow;
    }

    internal int VisibleLimit { get; set; } = 1;
    internal event Action<AlertPopupCard>? DismissRequested;

    private void DismissCard(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: AlertPopupCard card }) DismissRequested?.Invoke(card);
    }

    internal void ShowNewest() => CardScroll.Offset = default;

    private void UpdateOverflow(object? sender, EventArgs args)
    {
        var count = AlertsItemsControl.ItemCount;
        var limit = Math.Max(1, VisibleLimit);
        var overflow = count > limit;
        var max = overflow && AlertsItemsControl.ContainerFromIndex(limit) is { } next && next.Bounds.Y > 0
            ? next.Bounds.Y : double.PositiveInfinity;
        if (CardScroll.MaxHeight != max) CardScroll.MaxHeight = max;
        var hidden = 0;
        if (CardScroll.Viewport.Height > 0)
            for (var i = 0; i < count; i++)
                if (AlertsItemsControl.ContainerFromIndex(i) is { } row &&
                    (row.Bounds.Bottom <= CardScroll.Offset.Y || row.Bounds.Top >= CardScroll.Offset.Y + CardScroll.Viewport.Height))
                    hidden++;
        OverflowLabel.IsVisible = hidden > 0;
        if (hidden > 0) OverflowLabel.Text = $"{hidden} more · Scroll for alerts";
    }

    private static void InvokeConversation(object? sender)
    {
        if (sender is Control { DataContext: AlertPopupCard card })
            card.OpenConversation?.Invoke();
    }

    private void OnConversationClicked(object? sender, RoutedEventArgs e) => InvokeConversation(sender);

    private async void OnFeedLinkActivated(object? sender, XmppLinkActivatedEventArgs e)
    {
        if (XmppClient is { } client)
            await XmppLinkOpening.OpenAsync(this, client, e.Url);
        else
            ExternalUrlLauncher.Open(e.Url.AbsoluteUri);
    }

    private async void OnFeedOpenMumble(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: Uri url }) return;
        if (XmppClient is { } client)
            await XmppLinkOpening.OpenAsync(this, client, url);
        else
            ExternalUrlLauncher.Open(url.AbsoluteUri);
    }

    private async void OnFeedShowOnMap(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string system } || string.IsNullOrWhiteSpace(system)) return;
        if (DataContext is not MainWindowViewModel vm) return;
        var systemId = await vm.ResolveSystemIdByNameAsync(system.Trim());
        if (systemId > 0)
            SystemNavigationRequested?.Invoke(systemId);
    }

    private void ApplyDragModeVisuals()
    {
        RootBorder.Background = IsDragModeEnabled
            ? ThemeResources.Brush("Alert.Card")
            : null;
        RootBorder.BorderBrush = IsDragModeEnabled
            ? ThemeResources.Brush("Status.Info")
            : null;
        RootBorder.BorderThickness = IsDragModeEnabled
            ? new Thickness(1)
            : new Thickness(0);
        RootBorder.CornerRadius = IsDragModeEnabled
            ? new CornerRadius(6)
            : new CornerRadius(0);
    }

    internal void PlaceAt(PixelPoint position)
    {
        _capturePlacementDrag = false;
        if (Position != position) Position = position;
    }

    private void OnRootPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!IsDragModeEnabled || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        try
        {
            _capturePlacementDrag = true;
            BeginMoveDrag(e);
            e.Handled = true;
        }
        catch
        {
            _capturePlacementDrag = false;
        }
    }

    private void OnRootPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_capturePlacementDrag)
        {
            return;
        }

        _capturePlacementDrag = false;
        DragPositionCommitted?.Invoke(this, Position);
        e.Handled = true;
    }

    private void OnWindowPositionChanged(object? sender, PixelPointEventArgs e)
    {
        if (!_capturePlacementDrag)
        {
            return;
        }

        DragPositionCommitted?.Invoke(this, e.Point);
    }

    private void OnZkillmailLinkClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AlertPopupCard { ZkillmailCard: { } card } } || string.IsNullOrWhiteSpace(card.KillmailUrl))
        {
            return;
        }

        OpenUrl(card.KillmailUrl);
    }

    private void OnIntelHostilePortraitClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: IntelOverlayHostileCard hostile } || hostile.CharacterId is null)
        {
            return;
        }

        OpenUrl($"https://zkillboard.com/character/{hostile.CharacterId.Value}/");
    }

    private void OnIntelHostileCorporationClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: IntelOverlayHostileCard hostile } || hostile.CorporationId is null)
        {
            return;
        }

        OpenUrl($"https://zkillboard.com/corporation/{hostile.CorporationId.Value}/");
    }

    private void OnIntelHostileAllianceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: IntelOverlayHostileCard hostile } || hostile.AllianceId is null)
        {
            return;
        }

        OpenUrl($"https://zkillboard.com/alliance/{hostile.AllianceId.Value}/");
    }

    private void OnZkillVictimPortraitClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AlertPopupCard { ZkillmailCard: { } card } } || card.Victim.CharacterId is null)
        {
            return;
        }

        OpenUrl($"https://zkillboard.com/character/{card.Victim.CharacterId.Value}/");
    }

    private void OnZkillVictimCorporationClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AlertPopupCard { ZkillmailCard: { } card } } || card.Victim.CorporationId is null)
        {
            return;
        }

        OpenUrl($"https://zkillboard.com/corporation/{card.Victim.CorporationId.Value}/");
    }

    private void OnZkillVictimAllianceClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AlertPopupCard { ZkillmailCard: { } card } } || card.Victim.AllianceId is null)
        {
            return;
        }

        OpenUrl($"https://zkillboard.com/alliance/{card.Victim.AllianceId.Value}/");
    }

    private static void OpenUrl(string url)
    {
        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
        }
    }

    private void OnIntelCardSystemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AlertPopupCard { IntelCard: { } card } } ||
            card.SolarSystemId <= 0)
        {
            return;
        }

        SystemNavigationRequested?.Invoke(card.SolarSystemId);
    }

    private void OnZkillCardSystemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AlertPopupCard { ZkillmailCard: { } card } } ||
            card.SolarSystemId <= 0)
        {
            return;
        }

        SystemNavigationRequested?.Invoke(card.SolarSystemId);
    }

    private void OnEnvironmentalCardSystemClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control { DataContext: AlertPopupCard { EnvironmentalCard: { } card } } ||
            card.SolarSystemId <= 0)
        {
            return;
        }

        SystemNavigationRequested?.Invoke(card.SolarSystemId);
    }
}
