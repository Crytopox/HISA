using System.Globalization;
using Avalonia.Data.Converters;

namespace Hisa.App.Converters;

/// <summary>Resolve a presentation role to a brush that tracks the active theme.</summary>
public sealed class IndicatorBrushConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        ThemeResources.Brush(value switch
        {
            bool favorite => favorite ? "Status.Warning" : "Text.Muted",
            string role when Hisa.Core.Theming.ThemeCatalog.Tokens.TryGetValue(role, out var token)
                && token.Kind == Hisa.Core.Models.TokenKind.Color => role,
            _ => "Text.Secondary"
        });

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
