using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace Hisa.App.Converters;

public sealed class DebugSourceTagBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var tag = value?.ToString() ?? "APP";
        var mode = parameter?.ToString();

        var role = tag.ToUpperInvariant() switch { "NET" => "Success", "ESI" => "Warning", _ => "Info" };
        return ThemeResources.Brush("Status." + role + (mode == "Bg" ? "Surface" : ""));
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
