namespace Lumen.Roslyn.Slicing;

/// <summary>
/// The repository's code as a graph: files and members linked by how they use each other. Names are qualified by namespace, usings and folder, so every page's <c>EditModel</c> is
/// told apart; an interface with one implementation is followed to it, with several each is a possible link.
/// </summary>
public sealed class LinkGraph
{
    private readonly Dictionary<string, List<Link>> _out = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Link>> _in = new(StringComparer.Ordinal);

    public LinkGraph(RepositoryIndex index, IEnumerable<Link> links)
    {
        Index = index;
        foreach (Link link in links.Distinct())
        {
            Add(_out, link.From, link);
            if (link.To.Length > 0)
            {
                Add(_in, link.To, link);
            }
        }
    }

    public RepositoryIndex Index { get; }

    public IEnumerable<Link> All => _out.Values.SelectMany(l => l);

    public IReadOnlyList<Link> From(string node) => _out.TryGetValue(node, out List<Link>? links) ? links : [];

    public IReadOnlyList<Link> To(string node) => _in.TryGetValue(node, out List<Link>? links) ? links : [];

    private static void Add(Dictionary<string, List<Link>> map, string key, Link link)
    {
        if (!map.TryGetValue(key, out List<Link>? list))
        {
            map[key] = list = [];
        }

        list.Add(link);
    }

    /// <summary>The file a node belongs to: "a/b.cs::T.M" → "a/b.cs".</summary>
    public static string FileOf(string node)
    {
        int at = node.IndexOf("::", StringComparison.Ordinal);
        return at < 0 ? node : node[..at];
    }
}
