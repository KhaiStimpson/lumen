namespace Lumen.Triage;

/// <summary>
/// A per-run cache so PR-wide analyses (rename maps, moved bodies) are computed once. Parsed files are many times the
/// size of their text, and a large pull request has thousands of hunks, each with a whole file of its own to judge it by:
/// those are kept only while the pipeline is at that file or hunk.
/// </summary>
public sealed class TriageWorkspace
{
    private readonly Dictionary<string, object?> _run = new(StringComparer.Ordinal);
    private readonly Scope _file = new();
    private readonly Scope _hunk = new();

    /// <summary>Kept until triage ends: for facts about the whole pull request, never for trees.</summary>
    public T GetOrAdd<T>(string key, Func<T> create) => GetOrAdd(_run, key, create);

    /// <summary>Kept until something of another file is asked for.</summary>
    public T GetOrAddForFile<T>(HunkContext context, string key, Func<T> create) => GetOrAdd(_file.At(context.File), key, create);

    /// <summary>Kept until something of another hunk is asked for.</summary>
    public T GetOrAddForHunk<T>(HunkContext context, string key, Func<T> create) => GetOrAdd(_hunk.At(context.Hunk), key, create);

    private static T GetOrAdd<T>(Dictionary<string, object?> cache, string key, Func<T> create)
    {
        if (cache.TryGetValue(key, out object? existing))
        {
            return (T)existing!;
        }

        T value = create();
        cache[key] = value;
        return value;
    }

    /// <summary>What is kept about one file or hunk, the last one asked about.</summary>
    private sealed class Scope
    {
        private object? _owner;
        private Dictionary<string, object?> _cache = new(StringComparer.Ordinal);

        public Dictionary<string, object?> At(object owner)
        {
            if (!ReferenceEquals(_owner, owner))
            {
                (_owner, _cache) = (owner, new Dictionary<string, object?>(StringComparer.Ordinal));
            }

            return _cache;
        }
    }
}
