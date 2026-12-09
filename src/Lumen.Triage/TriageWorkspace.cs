namespace Lumen.Analysis;

/// <summary>A per-run cache so PR-wide analyses (rename maps, moved bodies) are computed once.</summary>
public sealed class TriageWorkspace
{
    private readonly Dictionary<string, object?> _cache = new(StringComparer.Ordinal);

    public T GetOrAdd<T>(string key, Func<T> create)
    {
        if (_cache.TryGetValue(key, out object? existing))
        {
            return (T)existing!;
        }

        T value = create();
        _cache[key] = value;
        return value;
    }
}
