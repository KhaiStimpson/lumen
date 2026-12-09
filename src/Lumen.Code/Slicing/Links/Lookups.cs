using System.Text.RegularExpressions;
using static Lumen.Roslyn.Slicing.Links.BuildOutputLinks;

namespace Lumen.Roslyn.Slicing.Links;

/// <summary>
/// Lookups the resolver would otherwise answer by scanning the whole repository once per view, element or script
/// tag, which made building the graph quadratic on a large repository. One set per index.
/// </summary>
internal sealed class Lookups
{
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<RepositoryIndex, Lookups> All = [];
    private readonly RepositoryIndex _index;
    private readonly Lock _gate = new();
    private Dictionary<string, List<string>>? _wwwroot;
    private Dictionary<string, List<string>>? _razorByName;
    private Dictionary<string, string>? _razorByPath;
    private Dictionary<string, string>? _byPath;
    private Dictionary<string, List<(string Element, TypeInfo Type)>>? _attributeHelpers;
    private Dictionary<string, List<string>>? _byName;

    private Lookups(RepositoryIndex index) => _index = index;

    public static Lookups For(RepositoryIndex index) => All.GetValue(index, i => new Lookups(i));

    public System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> ViewComponents { get; } = new(StringComparer.Ordinal);

    public System.Collections.Concurrent.ConcurrentDictionary<string, TypeInfo?> TagHelpers { get; } = new(StringComparer.Ordinal);

    /// <summary>
    /// Tag helpers that target attributes, by attribute name (lower case): each <c>[HtmlTargetElement]</c> with an
    /// <c>Attributes = "a, b"</c> list, with the element it requires ("*" for any). Built once.
    /// </summary>
    public Dictionary<string, List<(string Element, TypeInfo Type)>> AttributeTagHelpers()
    {
        lock (_gate)
        {
            if (_attributeHelpers is not null)
            {
                return _attributeHelpers;
            }

            Dictionary<string, List<(string, TypeInfo)>> map = new(StringComparer.Ordinal);
            foreach (TypeInfo type in _index.Types.Where(t => !t.IsInterface))
            {
                foreach (string attribute in type.AttributeText.Where(a => a.StartsWith("HtmlTargetElement", StringComparison.Ordinal)))
                {
                    Match names = Regex.Match(attribute, @"Attributes\s*=\s*""(?<a>[^""]+)""");
                    if (!names.Success)
                    {
                        continue;
                    }

                    string tag = Regex.Match(attribute, @"^HtmlTargetElement\s*\(\s*""(?<t>[^""]+)""") is { Success: true } t ? t.Groups["t"].Value.ToLowerInvariant() : "*";

                    // "date-picker, [data-mask], asp-format" → names; a selector's value part ("[x=y]") is dropped.
                    foreach (string raw in names.Groups["a"].Value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                    {
                        string attr = raw.Trim('[', ']').Split('=', '^', '$')[0].Trim().ToLowerInvariant();
                        if (attr.Length == 0)
                        {
                            continue;
                        }

                        if (!map.TryGetValue(attr, out List<(string, TypeInfo)>? list))
                        {
                            map[attr] = list = [];
                        }

                        list.Add((tag, type));
                    }
                }
            }

            return _attributeHelpers = map;
        }
    }

    public System.Collections.Concurrent.ConcurrentDictionary<string, List<string>> Globs { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Any file at this path (case-insensitive), as the index spells it.</summary>
    public string? PathAt(string path)
    {
        lock (_gate)
        {
            _byPath ??= _index.AllPaths.GroupBy(p => p, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }

        return _byPath.GetValueOrDefault(path);
    }

    /// <summary>Every file with this file name (case-insensitive), in the index's order.</summary>
    public List<string> PathsNamed(string fileName)
    {
        lock (_gate)
        {
            _byName ??= _index.AllPaths.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        }

        return _byName.GetValueOrDefault(fileName) ?? [];
    }

    /// <summary>The Razor view at this path (case-insensitive), as the index spells it.</summary>
    public string? RazorAt(string path)
    {
        lock (_gate)
        {
            _razorByPath ??= _index.Razor.Keys.GroupBy(p => p, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        }

        return _razorByPath.GetValueOrDefault(path);
    }

    /// <summary>
    /// The <paramref name="fileName"/> files (<c>_ViewImports.cshtml</c>, <c>_ViewStart.cshtml</c>) in the folders at or
    /// above <paramref name="view"/>'s, outermost first: the order Razor applies them.
    /// </summary>
    public List<string> AppliesTo(string view, string fileName)
    {
        List<string> found = new();
        string dir = Path.GetDirectoryName(view)?.Replace('\\', '/') ?? "";
        while (true)
        {
            if (RazorAt(dir.Length == 0 ? fileName : dir + "/" + fileName) is { } file && file != view)
            {
                found.Add(file);
            }

            if (dir.Length == 0)
            {
                break;
            }

            dir = dir.Contains('/', StringComparison.Ordinal) ? dir[..dir.LastIndexOf('/')] : "";
        }

        found.Reverse();
        return found;
    }

    private List<(string Output, List<string> Inputs, string Config, int Line)>? _buildOutputs;

    public List<(string Output, List<string> Inputs, string Config, int Line)> BuildOutputs(Func<List<(string, List<string>, string, int)>> build)
    {
        lock (_gate)
        {
            return _buildOutputs ??= build();
        }
    }

    /// <summary>Razor views with this file name (case-insensitive), in the index's order.</summary>
    public List<string> RazorNamed(string fileName)
    {
        lock (_gate)
        {
            _razorByName ??= _index.Razor.Keys.GroupBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key!, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
        }

        return [.. _razorByName.GetValueOrDefault(fileName) ?? []];
    }

    /// <summary>Paths ending in "wwwroot/" + <paramref name="relative"/> (case-insensitive), in the index's order.</summary>
    public List<string> UnderWwwroot(string relative)
    {
        lock (_gate)
        {
            _wwwroot ??= BuildWwwroot(_index);
        }

        return _wwwroot.GetValueOrDefault(relative) ?? [];
    }

    private static Dictionary<string, List<string>> BuildWwwroot(RepositoryIndex index)
    {
        const string root = "wwwroot/";
        Dictionary<string, List<string>> map = new(StringComparer.OrdinalIgnoreCase);
        foreach (string path in index.AllPaths)
        {
            for (int at = path.IndexOf(root, StringComparison.OrdinalIgnoreCase); at >= 0; at = path.IndexOf(root, at + 1, StringComparison.OrdinalIgnoreCase))
            {
                string key = path[(at + root.Length)..];
                if (!map.TryGetValue(key, out List<string>? list))
                {
                    map[key] = list = [];
                }

                if (!list.Contains(path))
                {
                    list.Add(path);
                }
            }
        }

        return map;
    }
}
