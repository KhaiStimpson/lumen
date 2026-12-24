using System.Diagnostics.CodeAnalysis;

namespace Lumen.App.ViewModels;

/// <summary>
/// What a review keeps of the files it has shown, so going back to one is instant: the most recently used, up to
/// <paramref name="capacity"/> (in whatever <paramref name="weigh"/> counts). Older ones are asked for again. An entry
/// <paramref name="isNeeded"/> names stays however old it is, and so does the newest however big it is.
/// </summary>
internal sealed class RecentCache<TKey, TValue>(long capacity, Func<TValue, long> weigh, Func<TKey, bool> isNeeded)
    where TKey : notnull
{
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries = [];

    /// <summary>Most recently used first.</summary>
    private readonly LinkedList<Entry> _order = [];

    public int Count => _entries.Count;

    /// <summary>The weight of everything kept.</summary>
    public long Weight { get; private set; }

    public bool TryGetValue(TKey key, [MaybeNullWhen(false)] out TValue value)
    {
        if (!_entries.TryGetValue(key, out LinkedListNode<Entry>? node))
        {
            value = default;
            return false;
        }

        _order.Remove(node);
        _order.AddFirst(node);
        value = node.Value.Value;
        return true;
    }

    public void Set(TKey key, TValue value)
    {
        Remove(key);
        Entry entry = new(key, value, weigh(value));
        _entries[key] = _order.AddFirst(entry);
        Weight += entry.Weight;
        Trim();
    }

    public bool Remove(TKey key)
    {
        if (!_entries.Remove(key, out LinkedListNode<Entry>? node))
        {
            return false;
        }

        _order.Remove(node);
        Weight -= node.Value.Weight;
        return true;
    }

    public void RemoveWhere(Func<TValue, bool> matches)
    {
        foreach (Entry entry in _order.Where(e => matches(e.Value)).ToList())
        {
            Remove(entry.Key);
        }
    }

    public void Clear()
    {
        _entries.Clear();
        _order.Clear();
        Weight = 0;
    }

    private void Trim()
    {
        LinkedListNode<Entry>? node = _order.Last;
        while (Weight > capacity && node is not null && node != _order.First)
        {
            LinkedListNode<Entry>? newer = node.Previous;
            if (!isNeeded(node.Value.Key))
            {
                Remove(node.Value.Key);
            }

            node = newer;
        }
    }

    private readonly record struct Entry(TKey Key, TValue Value, long Weight);
}
