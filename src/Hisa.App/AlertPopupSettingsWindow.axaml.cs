using Avalonia.Controls;
using Avalonia.Interactivity;
using Hisa.Core.Models;

namespace Hisa.App;

public partial class AlertPopupSettingsWindow : Window
{
    private readonly MainWindowViewModel? _vm;
    private bool _placementModeActive;
    private AlertPopupSettings _placementSettings = new();
    public event EventHandler<bool>? PlacementModeChanged;
    public event EventHandler? SettingsSaved;

    public AlertPopupSettingsWindow()
    {
        InitializeComponent();
        PopupAnchorComboBox.ItemsSource = Enum.GetValues<AlertPopupAnchor>();
    }

    public AlertPopupSettingsWindow(MainWindowViewModel vm) : this()
    {
        _vm = vm;
        LoadFromViewModel();
    }

    private void LoadFromViewModel()
    {
        if (_vm is null)
        {
            return;
        }

        var popup = _placementSettings = _vm.GetAlertPopupSettingsSnapshot();
        PopupEnabledCheckBox.IsChecked = popup.Enabled;
        PopupMaxCardsTextBox.Text = popup.MaxCards.ToString();
        PopupAutoDismissTextBox.Text = popup.AutoDismissSeconds.ToString();
        PopupWidthTextBox.Text = popup.Width.ToString();
        PopupHeightTextBox.Text = popup.Height.ToString();
        PopupOpacitySlider.Value = Math.Clamp(popup.Opacity * 100.0, 20.0, 100.0);
        PopupAnchorComboBox.SelectedItem = popup.Anchor;
        PopupOffsetXTextBox.Text = popup.OffsetX.ToString();
        PopupOffsetYTextBox.Text = popup.OffsetY.ToString();
    }

    private async void OnSaveClicked(object? sender, RoutedEventArgs e)
    {
        if (_vm is null)
        {
            return;
        }

        var maxCards = int.TryParse(PopupMaxCardsTextBox.Text, out var mc) ? mc : 8;
        var dismiss = int.TryParse(PopupAutoDismissTextBox.Text, out var ds) ? ds : 18;
        var width = int.TryParse(PopupWidthTextBox.Text, out var w) ? w : 250;
        var height = int.TryParse(PopupHeightTextBox.Text, out var h) ? h : 320;
        var opacity = Math.Clamp(PopupOpacitySlider.Value / 100.0, 0.2, 1.0);
        var offsetX = int.TryParse(PopupOffsetXTextBox.Text, out var ox) ? ox : 12;
        var offsetY = int.TryParse(PopupOffsetYTextBox.Text, out var oy) ? oy : 56;
        var anchor = PopupAnchorComboBox.SelectedItem is AlertPopupAnchor a ? a : AlertPopupAnchor.TopRight;

        // Editing the anchor or offsets explicitly returns to main-window-relative placement.
        var keepMonitor = anchor == _placementSettings.Anchor &&
            offsetX == _placementSettings.OffsetX && offsetY == _placementSettings.OffsetY;
        _placementSettings = new AlertPopupSettings
        {
            Enabled = PopupEnabledCheckBox.IsChecked == true,
            MaxCards = maxCards,
            AutoDismissSeconds = dismiss,
            Width = width,
            Height = height,
            Opacity = opacity,
            Anchor = anchor,
            OffsetX = offsetX,
            OffsetY = offsetY,
            MonitorPlacement = keepMonitor ? _placementSettings.MonitorPlacement : null
        };
        await _vm.SaveAlertPopupSettingsAsync(_placementSettings);
        SettingsSaved?.Invoke(this, EventArgs.Empty);
    }

    private void OnPlacementToggleClicked(object? sender, RoutedEventArgs e)
    {
        _placementModeActive = !_placementModeActive;
        PlacementModeChanged?.Invoke(this, _placementModeActive);
        ApplyPlacementModeUiState();
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    public void SetPlacementModeState(bool active)
    {
        _placementModeActive = active;
        ApplyPlacementModeUiState();
    }

    public void UpdateOffsetsFromPlacement(AlertPopupSettings settings)
    {
        _placementSettings = settings;
        PopupOffsetXTextBox.Text = settings.OffsetX.ToString();
        PopupOffsetYTextBox.Text = settings.OffsetY.ToString();
    }

    private void ApplyPlacementModeUiState()
    {
        PlacementToggleButton.Content = _placementModeActive ? "Stop placement" : "Start placement";
        PlacementStatusTextBlock.Text = _placementModeActive ? "Placement mode: On" : "Placement mode: Off";
    }
}
