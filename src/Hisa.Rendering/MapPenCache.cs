using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace Hisa.Rendering;

internal sealed class MapPenCache
{
    private const int MaxEntries = 2048;
    private readonly Dictionary<long, Pen> _pens = [];

    public Pen Get(Color color, double width)
    {
        var key = Pack(color, width);
        if (_pens.TryGetValue(key, out var pen))
        {
            return pen;
        }

        // Widths that scale with zoom produce a new key for nearly every frame while zooming;
        // cap the cache so it cannot grow without bound over a long session.
        if (_pens.Count >= MaxEntries)
        {
            _pens.Clear();
        }

        pen = new Pen(new ImmutableSolidColorBrush(color), width);
        _pens[key] = pen;
        return pen;
    }

    public void Clear() => _pens.Clear();

    private static long Pack(Color color, double width)
    {
        var widthMilli = Math.Clamp((int)Math.Round(width * 100.0), 0, 100_000);
        return ((long)color.ToUInt32() << 20) | (uint)widthMilli;
    }
}
