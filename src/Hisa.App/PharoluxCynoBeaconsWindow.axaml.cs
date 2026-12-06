using System.Collections.ObjectModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Hisa.Core.Models;

namespace Hisa.App;

public partial class PharoluxCynoBeaconsWindow : Window
{
    private readonly MainWindowViewModel _vm;
    private readonly ObservableCollection<PharoluxCynoBeaconListRow> _rows = [];

    public PharoluxCynoBeaconsWindow()
    {
        InitializeComponent();
        _vm = null!;
    }

    public PharoluxCynoBeaconsWindow(MainWindowViewModel vm) : this()
    {
        _vm = vm;
        SavedSystemsList.ItemsSource = _rows;
        Opened += async (_, _) => await RefreshSavedListAsync();
    }

    private async void OnImportClicked(object? sender, RoutedEventArgs e)
    {
        var mode = ImportModeCombo.SelectedIndex switch
        {
            1 => SovImportMode.UpdateOnChange,
            2 => SovImportMode.Append,
            _ => SovImportMode.Replace
        };

        var result = await _vm.ImportPharoluxCynoBeaconsAsync(ImportTextBox.Text ?? string.Empty, mode);
        StatusText.Text = $"Imported {result.ParsedSystems}, skipped {result.UnrecognizedNames} unrecognized, {result.TotalSystemsAfterImport} saved.";
        await RefreshSavedListAsync();
    }

    private async void OnAddClicked(object? sender, RoutedEventArgs e)
    {
        var system = AddSystemBox.Text?.Trim() ?? string.Empty;
        var saved = await _vm.AddPharoluxCynoBeaconAsync(system);
        StatusText.Text = saved
            ? $"Saved Pharolux Cyno Beacon for '{system}'."
            : $"Could not add '{system}'. That system was not found.";
        await RefreshSavedListAsync();
    }

    private async void OnRemoveClicked(object? sender, RoutedEventArgs e)
    {
        var system = RemoveSystemBox.Text?.Trim() ?? string.Empty;
        var removed = await _vm.RemovePharoluxCynoBeaconAsync(system);
        StatusText.Text = removed
            ? $"Removed Pharolux Cyno Beacon for '{system}'."
            : $"No Pharolux Cyno Beacon stored for '{system}'.";
        await RefreshSavedListAsync();
    }

    private async Task RefreshSavedListAsync()
    {
        var snapshot = await _vm.GetPharoluxCynoBeaconSnapshotAsync();
        _rows.Clear();
        foreach (var system in snapshot)
        {
            _rows.Add(new PharoluxCynoBeaconListRow { SystemName = system.SolarSystemName });
        }

        SavedHeader.Text = $"Saved systems ({_rows.Count})";
    }

    private void OnCloseClicked(object? sender, Avalonia.Interactivity.RoutedEventArgs e) => Close();
}

public sealed class PharoluxCynoBeaconListRow
{
    public required string SystemName { get; init; }
}
