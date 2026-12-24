using System.Runtime.CompilerServices;

namespace Hisa.Rendering.Tests;

public sealed class RecentCacheTests
{
    private long _now = 1_000_000;

    private RecentCache<string, object> Cache(int limit) =>
        new(limit, TimeSpan.FromMinutes(5), StringComparer.OrdinalIgnoreCase, () => _now);

    [Fact]
    public void DropsTheItemsUnusedForLongest()
    {
        var cache = Cache(3);
        foreach (var key in new[] { "a", "b", "c" })
        {
            cache[key] = key;
            _now += 1000;
        }

        _now += 600_000;
        Assert.True(cache.TryGetValue("A", out var kept)); // used again, so "b" is now the oldest
        Assert.Equal("a", kept);
        cache["d"] = "d";

        Assert.Equal(3, cache.Count);
        Assert.False(cache.ContainsKey("b"));
        Assert.True(cache.ContainsKey("a"));
        Assert.True(cache.ContainsKey("c"));
        Assert.True(cache.ContainsKey("d"));
    }

    [Fact]
    public void KeepsEverythingInUseEvenAboveTheLimit()
    {
        var cache = Cache(3);
        for (var i = 0; i < 10; i++) cache[$"{i}"] = i;
        Assert.Equal(10, cache.Count);

        // Drawn every minute: nothing is dropped, so nothing has to be loaded again.
        for (var minute = 0; minute < 10; minute++)
        {
            _now += 60_000;
            for (var i = 0; i < 10; i++) Assert.True(cache.ContainsKey($"{i}"));
        }

        cache["new"] = "new";
        Assert.Equal(11, cache.Count);

        _now += 600_000;
        cache["later"] = "later";
        Assert.Equal(3, cache.Count);
        Assert.True(cache.ContainsKey("later"));
    }

    [Fact]
    public void ReplacesAnItemUnderTheSameKey()
    {
        var cache = Cache(2);
        cache["a"] = "old";
        cache["A"] = "new";
        Assert.Equal(1, cache.Count);
        Assert.True(cache.TryGetValue("a", out var value));
        Assert.Equal("new", value);
        Assert.True(cache.Remove("a"));
        Assert.False(cache.ContainsKey("a"));
    }

    [Fact]
    public void LetsGoOfDroppedItems()
    {
        var cache = Cache(1);
        var dropped = Fill(cache);
        _now += 600_000;
        cache["next"] = new object();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
        Assert.False(dropped.TryGetTarget(out _));
        Assert.Equal(1, cache.Count);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static WeakReference<object> Fill(RecentCache<string, object> cache)
    {
        var item = new object();
        cache["first"] = item;
        return new(item);
    }
}
