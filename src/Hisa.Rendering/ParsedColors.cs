using System.Collections.Concurrent;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Hisa.Rendering;

/// <summary>
/// Parse-once cache for literal colour strings used in draw paths, so a frame does not
/// re-parse the same hex strings and allocate new brushes for every node and label.
/// </summary>
internal static class ParsedColors
{
    private static readonly ConcurrentDictionary<string, Color> Colors = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, IImmutableSolidColorBrush> Brushes = new(StringComparer.Ordinal);

    public static Color Color(string value) => Colors.GetOrAdd(value, static v => Avalonia.Media.Color.Parse(v));

    /// <summary>Parses a user-configurable colour, falling back when it is missing or invalid.</summary>
    public static Color ColorOr(string? value, string fallback)
    {
        if (value is not null)
        {
            if (Colors.TryGetValue(value, out var cached))
            {
                return cached;
            }

            if (Avalonia.Media.Color.TryParse(value, out var parsed))
            {
                Colors.TryAdd(value, parsed);
                return parsed;
            }
        }

        return Color(fallback);
    }

    public static IImmutableSolidColorBrush Brush(string value) =>
        Brushes.GetOrAdd(value, static v => new ImmutableSolidColorBrush(Color(v)));
}
