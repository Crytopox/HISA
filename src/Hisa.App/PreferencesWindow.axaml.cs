using System.Globalization;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
namespace Hisa.App;

public partial class PreferencesWindow : Window
{
    public PreferencesWindow()
    {
        InitializeComponent();
    }

    public PreferencesWindow(MainWindowViewModel vm) : this()
    {
        DataContext = vm;
        ZkillMinimumValueBox.Text = vm.ZkillMinimumTotalValue.ToString("#,0", CultureInfo.InvariantCulture);
    }

    private bool _formattingZkillMinimumValue;

    private void OnZkillMinimumValueChanged(object? sender, TextChangedEventArgs e)
    {
        if (_formattingZkillMinimumValue || sender is not TextBox box || DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        var digits = new string((box.Text ?? string.Empty).Where(char.IsDigit).ToArray());
        var value = 0m;
        if (digits.Length > 0 &&
            decimal.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
        {
            value = parsed;
        }

        var formatted = value.ToString("#,0", CultureInfo.InvariantCulture);
        if (!string.Equals(box.Text, formatted, StringComparison.Ordinal))
        {
            _formattingZkillMinimumValue = true;
            box.Text = formatted;
            box.CaretIndex = formatted.Length;
            _formattingZkillMinimumValue = false;
        }

        vm.ZkillMinimumTotalValue = value;
    }

    private async void OnBrowseLogsRootPathClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm || StorageProvider is null)
        {
            return;
        }

        var folders = await StorageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = "Select EVE Logs Root Folder",
            AllowMultiple = false
        });

        var selected = folders.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrWhiteSpace(selected))
        {
            return;
        }

        vm.LogsRootPath = selected;
        vm.ValidateLogsRootPath();
    }

    private void OnValidateLogsRootPathClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        vm.ValidateLogsRootPath();
    }

    private async void OnSaveLogsRootPathClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not MainWindowViewModel vm)
        {
            return;
        }

        await vm.SaveLogsRootPathAsync();
        vm.ValidateLogsRootPath();
    }
}
