using Lumen.Analysis;
using Lumen.Domain;

namespace Lumen.Roslyn;

/// <summary>Type facts for every C# class in a checkout, plus the source text needed to show precedent.</summary>
public sealed class RepositoryTypeIndex
{
    private static readonly string[] IgnoredDirectories = ["bin", "obj", ".git", "node_modules", ".vs", "artifacts"];

    private readonly Dictionary<string, string[]> _lines;

    private RepositoryTypeIndex(IReadOnlyList<TypeFacts> types, Dictionary<string, string[]> lines, HashSet<string> declared)
    {
        Types = types;
        _lines = lines;
        DeclaredTypeNames = declared;
    }

    public IReadOnlyList<TypeFacts> Types { get; }

    /// <summary>Every type name declared in the repository; distinguishes repo concepts from framework ones.</summary>
    public IReadOnlySet<string> DeclaredTypeNames { get; }

    /// <summary>Builds an index from in-memory sources keyed by repository-relative path ('/' separators).</summary>
    public static RepositoryTypeIndex FromSources(IEnumerable<KeyValuePair<string, string>> sources)
    {
        List<TypeFacts> types = new List<TypeFacts>();
        Dictionary<string, string[]> lines = new Dictionary<string, string[]>(StringComparer.Ordinal);
        HashSet<string> declared = new HashSet<string>(StringComparer.Ordinal);

        foreach ((string path, string text) in sources)
        {
            if (MechanicalClassifier.Classify(path, []).IsMechanical)
            {
                continue;
            }

            lines[path] = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
            Microsoft.CodeAnalysis.SyntaxTree tree = TypeFactsExtractor.Parse(path, text);
            types.AddRange(TypeFactsExtractor.Extract(tree, path, IsTestPath(path)));
            declared.UnionWith(TypeFactsExtractor.DeclaredTypeNames(tree));
        }

        return new RepositoryTypeIndex(types, lines, declared);
    }

    public static async Task<RepositoryTypeIndex> BuildAsync(string root, CancellationToken cancellationToken)
    {
        List<string> files = EnumerateSourceFiles(root).ToList();
        KeyValuePair<string, string>[] sources = new KeyValuePair<string, string>[files.Count];

        await Parallel.ForEachAsync(
            Enumerable.Range(0, files.Count),
            cancellationToken,
            async (i, ct) =>
            {
                string text = await File.ReadAllTextAsync(files[i], ct).ConfigureAwait(false);
                sources[i] = new(Path.GetRelativePath(root, files[i]).Replace('\\', '/'), text);
            }).ConfigureAwait(false);

        return FromSources(sources);
    }

    public static bool IsTestPath(string path) => TestPaths.IsTest(path);

    public IEnumerable<TypeFacts> TypesIn(string path) => Types.Where(t => t.Path == path);

    /// <summary>Uses the supplied revision's text for snippets while retaining the indexed head facts.</summary>
    public RepositoryTypeIndex WithSourceOverrides(IReadOnlyDictionary<string, string> sources)
    {
        Dictionary<string, string[]> lines = new Dictionary<string, string[]>(_lines, StringComparer.Ordinal);
        foreach ((string path, string text) in sources)
        {
            lines[path] = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        }

        return new RepositoryTypeIndex(Types, lines, DeclaredTypeNames.ToHashSet(StringComparer.Ordinal));
    }

    /// <summary>Lines [start..end] (1-based, inclusive) of a file, clamped to the file.</summary>
    public (string Snippet, int StartLine) Snippet(string path, int start, int end)
    {
        if (!_lines.TryGetValue(path, out string[]? lines) || lines.Length == 0)
        {
            return ("", start);
        }

        start = Math.Clamp(start, 1, lines.Length);
        end = Math.Clamp(end, start, lines.Length);
        return (string.Join('\n', Dedent(lines[(start - 1)..end])), start);
    }

    private static IEnumerable<string> Dedent(string[] lines)
    {
        int indent = lines.Where(l => l.Trim().Length > 0)
            .Select(l => l.Length - l.TrimStart().Length)
            .DefaultIfEmpty(0)
            .Min();
        return lines.Select(l => l.Length >= indent ? l[indent..] : l.TrimStart());
    }

    private static IEnumerable<string> EnumerateSourceFiles(string root)
    {
        Stack<string> pending = new Stack<string>();
        pending.Push(root);
        while (pending.Count > 0)
        {
            string dir = pending.Pop();
            foreach (string sub in Directory.EnumerateDirectories(dir))
            {
                if (!IgnoredDirectories.Contains(Path.GetFileName(sub), StringComparer.OrdinalIgnoreCase))
                {
                    pending.Push(sub);
                }
            }

            foreach (string file in Directory.EnumerateFiles(dir, "*.cs"))
            {
                yield return file;
            }
        }
    }
}
