using Lumen.Domain;

namespace Lumen.Roslyn.Symbols;

/// <summary>
/// What the review changed, as symbol answers need it: which head paths are part of the change and which of their lines
/// were added or changed. Every location the symbol service returns is marked with these.
/// </summary>
public sealed class SymbolChange
{
    private readonly Dictionary<string, HashSet<int>> _headLines;

    private SymbolChange(Dictionary<string, HashSet<int>> headLines) => _headLines = headLines;

    public static SymbolChange None { get; } = new(new Dictionary<string, HashSet<int>>(StringComparer.Ordinal));

    /// <summary>The head side of a change: every file still present at head, with its added lines.</summary>
    public static SymbolChange From(IEnumerable<ChangedFile> files)
    {
        Dictionary<string, HashSet<int>> lines = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (ChangedFile file in files.Where(f => f.Kind != FileChangeKind.Deleted))
        {
            HashSet<int> added = new HashSet<int>();
            foreach (DiffLine line in file.Hunks.SelectMany(h => h.Lines))
            {
                if (line is { Kind: DiffLineKind.Added, NewNumber: { } number })
                {
                    added.Add(number);
                }
            }

            lines[file.Path.Replace('\\', '/')] = added;
        }

        return new SymbolChange(lines);
    }

    /// <summary>
    /// The base side of a change: every file that existed at the merge-base (its old path when renamed or deleted), with
    /// its removed lines. On the base side a "changed line" is one the review removed or changed.
    /// </summary>
    public static SymbolChange BaseOf(IEnumerable<ChangedFile> files)
    {
        Dictionary<string, HashSet<int>> lines = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        foreach (ChangedFile file in files.Where(f => f.Kind != FileChangeKind.Added))
        {
            HashSet<int> removed = new HashSet<int>();
            foreach (DiffLine line in file.Hunks.SelectMany(h => h.Lines))
            {
                if (line is { Kind: DiffLineKind.Removed, OldNumber: { } number })
                {
                    removed.Add(number);
                }
            }

            lines[(file.OldPath ?? file.Path).Replace('\\', '/')] = removed;
        }

        return new SymbolChange(lines);
    }

    /// <summary>For tests and tools: paths with their changed lines (on whichever side the queries read).</summary>
    public static SymbolChange Of(IReadOnlyDictionary<string, IEnumerable<int>> changedLines) =>
        new(changedLines.ToDictionary(kv => kv.Key.Replace('\\', '/'), kv => kv.Value.ToHashSet(), StringComparer.Ordinal));

    public IEnumerable<string> Paths => _headLines.Keys;

    public bool InChange(string path) => _headLines.ContainsKey(path);

    /// <summary>True when the 1-based head line was added or changed by the review.</summary>
    public bool IsChangedLine(string path, int line) => _headLines.TryGetValue(path, out HashSet<int>? lines) && lines.Contains(line);

    public IReadOnlySet<int> ChangedLines(string path) => _headLines.TryGetValue(path, out HashSet<int>? lines) ? lines : new HashSet<int>();
}
