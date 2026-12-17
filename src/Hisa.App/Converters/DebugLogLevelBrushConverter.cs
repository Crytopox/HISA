using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Microsoft.Extensions.Logging;

namespace Hisa.App.Converters;

public sealed class DebugLogLevelBrushConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var role = value switch
        {
            LogLevel.Debug => "Info",
            LogLevel.Information => "Success",
            LogLevel.Warning => "Warning",
            LogLevel.Error => "Error",
            LogLevel.Critical => "Critical",
            _ => null
        };
        bool background = parameter?.ToString() == "ChipBg";
        return ThemeResources.Brush(role is null ? (background ? "Surface.Secondary" : "Text.Muted") :
            "Status." + role + (background ? "Surface" : ""));
    }

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture)
        => throw new NotSupportedException();
}
