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
        InitializeAlliancePage(vm.Standings);
    }

    private bool _formattingZkillMinimumValue;

    private static readonly Dictionary<string, (string Title, string Subtitle)> PageInfo = new()
    {
        ["General"] = ("General", "How HISA behaves when windows close, and how the map window is laid out."),
        ["MapDisplay"] = ("Map display", "What systems and links look like on the map."),
        ["Overlays"] = ("Overlays", "Extra layers drawn on top of the map: wormholes, incursions, sov campaigns and Ansiblex links."),
        ["Intel"] = ("Intel and kills", "Threat profiling of reported pilots and which zKillmails are shown."),
        ["Alliance"] = ("Alliance", "Your alliance and the coalitions HISA knows, used for map sovereignty colors and friendly killmails."),
        ["Logs"] = ("Logs and mining", "Where HISA reads EVE logs from, and optional mining tracking."),
    };

    private void OnNavClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string page })
        {
            ShowPage(page);
        }
    }

    private void ShowPage(string page)
    {
        GeneralPage.IsVisible = page == "General";
        MapDisplayPage.IsVisible = page == "MapDisplay";
        OverlaysPage.IsVisible = page == "Overlays";
        IntelPage.IsVisible = page == "Intel";
        AlliancePage.IsVisible = page == "Alliance";
        LogsPage.IsVisible = page == "Logs";

        foreach (var nav in new[] { NavGeneral, NavMapDisplay, NavOverlays, NavIntel, NavAlliance, NavLogs })
        {
            nav.Classes.Set("active", Equals(nav.Tag, page));
        }

        if (PageInfo.TryGetValue(page, out var info))
        {
            PageTitle.Text = info.Title;
            PageSubtitle.Text = info.Subtitle;
        }

        PageScroller.Offset = default;
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e) => Close();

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
