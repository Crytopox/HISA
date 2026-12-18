using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;
using Hisa.Core.Theming;

namespace Hisa.App.Converters;

public sealed class JumpRangeOriginBrushConverter : IMultiValueConverter
{
    public object Convert(IList<object?> values, Type targetType, object? parameter, CultureInfo culture)
    {
        if (values[0] is not string color)
            return ThemeResources.Brush("Text.Primary");

        var background = values[1] is Color surface ? surface.ToString() : ThemeResources.Current["Alert.Panel"];
        return new SolidColorBrush(Color.Parse(ReadableColor.Ensure(color, background)));
    }
}
