using System.Collections.Concurrent;

namespace Hisa.Rendering;

/// <summary>
/// Keeps the most recently used items, for example downloaded portraits and logos. Above the limit the items
/// that were not used for longest go first. An item used in the last few minutes always stays: with more images
/// on screen than the limit, dropping those would load them again for every frame.
/// Dropped images are not disposed, because a card can still show one. Their memory is freed once nothing
/// refers to them any more.
/// </summary>
public sealed class RecentCache<TKey, TValue> where TKey : notnull
{
    private readonly ConcurrentDictionary<TKey, Entry> _entries;
    private readonly int _limit;
    private readonly long _keepMilliseconds;
    private readonly Func<long> _clock;

    public RecentCache(int limit, IEqualityComparer<TKey>? comparer = null)
        : this(limit, TimeSpan.FromMinutes(5), comparer, static () => Environment.TickCount64)
    {
    }

    internal RecentCache(int limit, TimeSpan keepFor, IEqualityComparer<TKey>? comparer, Func<long> clock)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        _limit = limit;
        _keepMilliseconds = (long)keepFor.TotalMilliseconds;
        _entries = new(comparer ?? EqualityComparer<TKey>.Default);
        _clock = clock;
    }

    public int Count => _entries.Count;

    public TValue this[TKey key]
    {
        set
        {
            _entries[key] = new Entry(value) { UsedAt = _clock() };
            Trim();
        }
    }

    public bool ContainsKey(TKey key) => TryGetValue(key, out _);

    public bool Remove(TKey key) => _entries.TryRemove(key, out _);

    public bool TryGetValue(TKey key, [System.Diagnostics.CodeAnalysis.MaybeNullWhen(false)] out TValue value)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            entry.UsedAt = _clock();
            value = entry.Value;
            return true;
        }

        value = default;
        return false;
    }

    private void Trim()
    {
        var overflow = _entries.Count - _limit;
        if (overflow <= 0) return;
        var unusedSince = _clock() - _keepMilliseconds;
        foreach (var entry in _entries.Where(entry => entry.Value.UsedAt <= unusedSince)
                     .OrderBy(entry => entry.Value.UsedAt).Take(overflow).ToArray())
            _entries.TryRemove(entry);
    }

    private sealed class Entry(TValue value)
    {
        public TValue Value { get; } = value;
        public long UsedAt { get; set; }
    }
}
