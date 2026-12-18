using Avalonia.Media;

namespace Hisa.Rendering;

/// <summary>
/// Per-control cache of text layouts for map labels that are redrawn every frame (security,
/// region, counters, badges...). Results are shared: callers must not mutate them. Kept per
/// control (not static) so layouts never outlive the font/platform resources they were built with.
/// UI thread only.
/// </summary>
internal sealed class MapTextCache
{
    public FontFamily Family { get; set; } = MapTypography.Family;
    private const int Capacity = 4096;
    private readonly Dictionary<Key, FormattedText> _cache = new(Capacity);

    private readonly record struct Key(string Text, double Size, FontWeight Weight, uint Color, object? Brush);

    public FormattedText Get(string text, double size, IBrush? brush, FontWeight weight = FontWeight.Normal)
    {
        weight = weight == default ? FontWeight.Normal : weight;
        var key = brush is ISolidColorBrush { Transform: null } solid && solid.Opacity >= 1.0
            ? new Key(text, size, weight, solid.Color.ToUInt32(), null)
            : new Key(text, size, weight, 0, brush);
        if (_cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        if (_cache.Count >= Capacity)
        {
            _cache.Clear();
        }

        cached = MapTypography.Create(text, size, brush, weight, family: Family);
        _cache[key] = cached;
        return cached;
    }

    public void Clear() => _cache.Clear();
}
