using Lumen.App.ViewModels;

namespace Lumen.App.Tests;

public sealed class RecentCacheTests
{
    [Fact]
    public void KeepsTheMostRecentlyUsedUpToItsCapacity()
    {
        RecentCache<string, int> cache = Cache(capacity: 10);
        cache.Set("a", 4);
        cache.Set("b", 4);
        Assert.True(cache.TryGetValue("a", out _));

        cache.Set("c", 4);

        Assert.False(cache.TryGetValue("b", out _));
        Assert.True(cache.TryGetValue("a", out int a));
        Assert.Equal(4, a);
        Assert.True(cache.TryGetValue("c", out _));
        Assert.Equal(8, cache.Weight);
    }

    [Fact]
    public void TheNewestStaysHoweverBigItIs()
    {
        RecentCache<string, int> cache = Cache(capacity: 10);
        cache.Set("a", 4);

        cache.Set("huge", 1000);

        Assert.True(cache.TryGetValue("huge", out _));
        Assert.Equal(1, cache.Count);
    }

    [Fact]
    public void WhatIsNeededStaysAndTheNextOldestGoes()
    {
        RecentCache<string, int> cache = Cache(capacity: 10, needed: "a");
        cache.Set("a", 5);
        cache.Set("b", 5);

        cache.Set("c", 5);

        Assert.True(cache.TryGetValue("a", out _));
        Assert.False(cache.TryGetValue("b", out _));
        Assert.True(cache.TryGetValue("c", out _));
    }

    [Fact]
    public void ReplacingRemovingAndClearingKeepTheWeightRight()
    {
        RecentCache<string, int> cache = Cache(capacity: 100);
        cache.Set("a", 5);
        cache.Set("a", 7);
        cache.Set("b", 20);
        Assert.Equal(27, cache.Weight);

        cache.RemoveWhere(v => v == 20);
        Assert.Equal(7, cache.Weight);
        Assert.False(cache.Remove("b"));

        cache.Clear();
        Assert.Equal(0, cache.Weight);
        Assert.Equal(0, cache.Count);
    }

    private static RecentCache<string, int> Cache(long capacity, string? needed = null) => new(capacity, weight => weight, key => key == needed);
}
