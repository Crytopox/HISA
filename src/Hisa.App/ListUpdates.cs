using Avalonia.Collections;

namespace Hisa.App;

/// <summary>Updates for lists on screen that leave everything unchanged alone, so the view does not build and draw it again.</summary>
internal static class ListUpdates
{
    /// <summary>The list already shown when the next one has the same content.</summary>
    public static IReadOnlyList<T> Keep<T>(IReadOnlyList<T> shown, IReadOnlyList<T> next) =>
        shown.SequenceEqual(next) ? shown : next;

    /// <summary>Replaces only the part between the first and the last difference.</summary>
    public static void ReplaceChanged<T>(AvaloniaList<T> shown, IReadOnlyList<T> rows)
    {
        var comparer = EqualityComparer<T>.Default;
        var start = 0;
        while (start < shown.Count && start < rows.Count && comparer.Equals(shown[start], rows[start])) start++;
        var end = 0;
        while (end < shown.Count - start && end < rows.Count - start &&
               comparer.Equals(shown[shown.Count - 1 - end], rows[rows.Count - 1 - end])) end++;
        if (shown.Count - end > start) shown.RemoveRange(start, shown.Count - end - start);
        if (rows.Count - end > start) shown.InsertRange(start, rows.Skip(start).Take(rows.Count - end - start).ToArray());
    }
}
