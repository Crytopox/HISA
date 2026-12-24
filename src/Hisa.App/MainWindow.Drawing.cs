using System.Text.Json;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Hisa.Rendering.Controls;

namespace Hisa.App;

public partial class MainWindow
{
    private static readonly string DrawingDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Hisa", "drawings");
    private readonly Dictionary<string, MapDrawing> _unsavedDrawings = [];
    private string? _drawingPath;
    private MapDrawing? _mapDrawing;

    private void InitializeDrawingTools(MainWindowViewModel vm)
    {
        DrawingToggle.IsCheckedChanged += (_, _) =>
        {
            var active = DrawingToggle.IsChecked == true && vm.ShowDrawingControls;
            DrawingPanel.IsVisible = active;
            MainMapControl.EnableDrawing(active);
            if (active) MainMapControl.Focus();
        };
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key != Key.Escape || !MainMapControl.DrawingEnabled) return;
            DrawingToggle.IsChecked = false;
            e.Handled = true;
        }, RoutingStrategies.Tunnel);

        DrawingColor.ColorChanged += (_, _) =>
        {
            MainMapControl.BrushColor = DrawingColor.Color;
            DrawBrush.IsChecked = true;
        };
        MainMapControl.BrushColor = DrawingColor.Color;
        foreach (var (name, hex) in new[]
        {
            ("Red", "#EF4444"), ("Orange", "#FF922B"), ("Yellow", "#FFDF38"), ("Green", "#40D982"),
            ("Blue", "#389BFF"), ("Purple", "#B77BFF"), ("White", "#FFFFFF"), ("Black", "#000000")
        })
        {
            var color = Color.Parse(hex);
            var button = new Button
            {
                Width = 20, Height = 20, MinHeight = 0, MinWidth = 0, Padding = new Thickness(0),
                Background = new SolidColorBrush(color), CornerRadius = new CornerRadius(10),
                BorderBrush = Brushes.Gray, BorderThickness = new Thickness(1)
            };
            ToolTip.SetTip(button, name);
            Avalonia.Automation.AutomationProperties.SetName(button, name);
            button.Click += (_, _) =>
            {
                DrawingColor.Color = color;
                DrawBrush.IsChecked = true;
            };
            DrawingColors.Children.Add(button);
        }
        MainMapControl.DrawingChanged += (_, _) => SaveMapDrawing();
        LoadMapDrawing(vm.DrawingMapKey);
    }

    private void OnClearDrawing(object? sender, RoutedEventArgs e)
    {
        ClearDrawingButton.Flyout?.Hide();
        MainMapControl.ClearDrawing();
    }

    private void LoadMapDrawing(string? key)
    {
        // Finish any captured stroke while the old map still owns the save path.
        MainMapControl.SetDrawing(null);
        _mapDrawing = null;
        _drawingPath = null;
        if (key is null) return;
        var path = Path.Combine(DrawingDirectory, key + ".json");
        try
        {
            if (!_unsavedDrawings.TryGetValue(path, out _mapDrawing))
            {
                var saved = File.Exists(path)
                    ? JsonSerializer.Deserialize(File.ReadAllBytes(path), AppJson.Default.SavedStrokeArray)
                        ?? throw new InvalidDataException("Empty drawing file.")
                    : [];
                _mapDrawing = new MapDrawing(saved);
            }
            _drawingPath = path;
            MainMapControl.SetDrawing(_mapDrawing);
        }
        catch (Exception ex)
        {
            // Never replace an unreadable drawing with an empty one.
            _boundVm?.ReportDrawingError($"Cannot load map drawing: {ex.Message}");
        }
    }

    private void SaveMapDrawing()
    {
        if (_drawingPath is null || _mapDrawing is null) return;
        try
        {
            Directory.CreateDirectory(DrawingDirectory);
            var temp = _drawingPath + ".tmp";
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(_mapDrawing.Save(), AppJson.Default.SavedStrokeArray));
            File.Move(temp, _drawingPath, overwrite: true);
            _unsavedDrawings.Remove(_drawingPath);
        }
        catch (Exception ex)
        {
            _unsavedDrawings[_drawingPath] = _mapDrawing;
            _boundVm?.ReportDrawingError($"Map drawing kept in memory only: {ex.Message}");
        }
    }
}
