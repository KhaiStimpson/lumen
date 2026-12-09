using Lumen.Domain;

namespace Lumen.Roslyn.Slicing;

/// <summary>Why one node links to another. Only some kinds make slice membership; the rest are shown, never merged.</summary>
public enum EdgeKind
{
    PageModel,
    Injects,
    References,
    DbSet,
    Partial,
    ViewComponent,
    TagHelper,
    Script,
    Ajax,
    IdSelector,
    Tests,
    Implements,

    /// <summary>A page links to another page (asp-page, RedirectToPage, Url.Page): shown, never merges slices.</summary>
    PageLink,

    /// <summary>Ambiguous or loose: two implementations, IEnumerable&lt;T&gt;, data-url, a URL built at run time.</summary>
    Possible,

    /// <summary>A script loaded by a layout: site-wide, never joins a page slice.</summary>
    SiteWide,

    /// <summary>
    /// A view's layout, <c>_ViewStart</c> or <c>_ViewImports</c> (a WebForms page's master page): site-wide, shown, never
    /// joins a page slice. It tells the slicer who uses a changed layout.
    /// </summary>
    Layout,

    /// <summary>
    /// A script or stylesheet imports another by path: <c>import … from './x.js'</c>, <c>import()</c>, <c>require</c>,
    /// <c>@use</c>, <c>@forward</c>, <c>@import</c>.
    /// </summary>
    Imports,

    /// <summary>
    /// An output is built from a source: a bundle from its inputs (<c>bundleconfig.json</c>), a <c>.css</c> from the
    /// <c>.scss</c> or <c>.less</c> beside it or named in <c>compilerconfig.json</c>.
    /// </summary>
    BuiltFrom,

    /// <summary>A script uses a namespace member (<c>Shop.OrderLines.render</c>) or jQuery plugin only one other script defines.</summary>
    UsesGlobal,
}

/// <summary>A link with its reason in words. <see cref="To"/> is empty for a possible link whose target is unknown.</summary>
public sealed record Link(string From, string To, EdgeKind Kind, string Reason, int Line = 0)
{
    public bool MakesMembership => Kind is not (EdgeKind.PageLink or EdgeKind.Possible or EdgeKind.SiteWide or EdgeKind.Layout);
}

/// <summary>A node's role, for reading order and for where growth stops.</summary>
public enum NodeRole
{
    EntityOrInput,
    Data,
    Service,
    PageModel,
    View,
    Style,
    Script,
    Test,
    Config,
    Other,
}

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

/// <summary>Every file the slicer reads: C#, Razor, scripts and WebForms markup, parsed once per head.</summary>
public sealed class RepositoryIndex
{
    private readonly Dictionary<string, List<TypeInfo>> _bySimpleName = new(StringComparer.Ordinal);

    public RepositoryIndex(
        IReadOnlyDictionary<string, CSharpFile> csharp,
        IReadOnlyDictionary<string, RazorFile> razor,
        IReadOnlyDictionary<string, ScriptFile> scripts,
        IReadOnlyDictionary<string, WebFormsFile> webForms,
        IReadOnlySet<string> allPaths,
        IReadOnlyDictionary<string, StyleFile>? styles = null,
        IReadOnlyDictionary<string, BuildConfigFile>? buildConfigs = null)
    {
        CSharp = csharp;
        Razor = razor;
        Scripts = scripts;
        WebForms = webForms;
        AllPaths = allPaths;
        Styles = styles ?? new Dictionary<string, StyleFile>();
        BuildConfigs = buildConfigs ?? new Dictionary<string, BuildConfigFile>();
        foreach (TypeInfo type in csharp.Values.SelectMany(f => f.Types))
        {
            if (!_bySimpleName.TryGetValue(type.SimpleName, out List<TypeInfo>? list))
            {
                _bySimpleName[type.SimpleName] = list = [];
            }

            list.Add(type);
        }

        GlobalUsings = [.. csharp.Values.SelectMany(f => f.GlobalUsings).Distinct(StringComparer.Ordinal)];
    }

    public IReadOnlyDictionary<string, CSharpFile> CSharp { get; }

    public IReadOnlyDictionary<string, RazorFile> Razor { get; }

    public IReadOnlyDictionary<string, ScriptFile> Scripts { get; }

    public IReadOnlyDictionary<string, WebFormsFile> WebForms { get; }

    /// <summary>Hand-written stylesheets (.css, .scss, .sass, .less); never minified or vendored ones.</summary>
    public IReadOnlyDictionary<string, StyleFile> Styles { get; }

    /// <summary>bundleconfig.json and compilerconfig.json: which sources build which outputs.</summary>
    public IReadOnlyDictionary<string, BuildConfigFile> BuildConfigs { get; }

    public IReadOnlySet<string> AllPaths { get; }

    public IReadOnlyList<string> GlobalUsings { get; }

    public IEnumerable<TypeInfo> Types => CSharp.Values.SelectMany(f => f.Types);

    public IReadOnlyList<TypeInfo> Named(string simpleName) => _bySimpleName.TryGetValue(simpleName, out List<TypeInfo>? list) ? list : [];

    /// <summary>Files larger than this (about 2 MB) are generated or bundled, not read for links.</summary>
    public const int MaxIndexedChars = 2_000_000;

    /// <summary>
    /// The files worth reading for links: code, views, scripts, stylesheets, WebForms markup and bundling configs; never
    /// build output, vendored libraries or minified files.
    /// </summary>
    public static bool IsIndexed(string path)
    {
        string p = path.Replace('\\', '/');
        if (p.Split('/').Any(s => s is "bin" or "obj" or "node_modules" or ".git" or ".vs") || ("/" + p).Contains("/wwwroot/lib/", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".min.css", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return IsBuildConfig(p) || Path.GetExtension(p).ToLowerInvariant() is ".cs" or ".cshtml" or ".js" or ".mjs" or ".aspx" or ".ascx" or ".master" or ".css" or ".scss" or ".sass" or ".less";
    }

    private static bool IsBuildConfig(string path) => Path.GetFileName(path).ToLowerInvariant() is "bundleconfig.json" or "compilerconfig.json";

    /// <summary>Parses files; a file that can't be read is left out rather than failing the whole index.</summary>
    public static RepositoryIndex Build(IEnumerable<KeyValuePair<string, string>> files) => Build(files, cache: null);

    /// <summary>
    /// Parses files, reusing <paramref name="cache"/>'s parse of any file whose path and content are unchanged, so a new
    /// commit only re-reads what it changed.
    /// </summary>
    public static RepositoryIndex Build(IEnumerable<KeyValuePair<string, string>> files, ParsedFileCache? cache)
    {
        Dictionary<string, CSharpFile> csharp = new Dictionary<string, CSharpFile>(StringComparer.Ordinal);
        Dictionary<string, RazorFile> razor = new Dictionary<string, RazorFile>(StringComparer.Ordinal);
        Dictionary<string, ScriptFile> scripts = new Dictionary<string, ScriptFile>(StringComparer.Ordinal);
        Dictionary<string, WebFormsFile> webForms = new Dictionary<string, WebFormsFile>(StringComparer.Ordinal);
        Dictionary<string, StyleFile> styles = new Dictionary<string, StyleFile>(StringComparer.Ordinal);
        Dictionary<string, BuildConfigFile> buildConfigs = new Dictionary<string, BuildConfigFile>(StringComparer.Ordinal);
        HashSet<string> all = new HashSet<string>(StringComparer.Ordinal);
        List<(string Path, string Text)> toParse = new List<(string Path, string Text)>();
        foreach ((string rawPath, string text) in files)
        {
            string path = rawPath.Replace('\\', '/');
            all.Add(path);

            // Known to exist (a script tag can point at it), but not read for links: outside the indexed kinds,
            // minified, or too big to be hand-written (generated code, bundles).
            if (IsIndexed(path) && text.Length <= MaxIndexedChars)
            {
                toParse.Add((path, text));
            }
        }

        // Parsed in parallel, added in the files' order so the graph (and its link order) doesn't depend on timing.
        object?[] results = new object?[toParse.Count];
        Parallel.For(0, toParse.Count, i =>
        {
            (string path, string text) = toParse[i];
            try
            {
                results[i] = cache is null ? Parse(path, text) : cache.GetOrParse(path, text, Parse);
            }
            catch (Exception)
            {
                // An unreadable file simply has no links.
            }
        });

        for (int i = 0; i < toParse.Count; i++)
        {
            string path = toParse[i].Path;
            switch (results[i])
            {
                case CSharpFile cs:
                    csharp[path] = cs;
                    break;
                case RazorFile view:
                    razor[path] = view;
                    break;
                case ScriptFile script:
                    scripts[path] = script;
                    break;
                case WebFormsFile form:
                    webForms[path] = form;
                    break;
                case StyleFile style:
                    styles[path] = style;
                    break;
                case BuildConfigFile config:
                    buildConfigs[path] = config;
                    break;
            }
        }

        return new RepositoryIndex(csharp, razor, scripts, webForms, all, styles, buildConfigs);
    }

    private static object? Parse(string path, string text) => IsBuildConfig(path) ? MarkupReaders.ReadBuildConfig(path, text) : Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cs" => CSharpReader.Read(path, text),
        ".cshtml" => MarkupReaders.ReadRazor(path, text),
        ".js" or ".mjs" => MarkupReaders.ReadScript(path, text),
        ".aspx" or ".ascx" or ".master" => MarkupReaders.ReadWebForms(path, text),
        ".css" or ".scss" or ".sass" or ".less" => MarkupReaders.ReadStyle(path, text),
        _ => null,
    };
}

/// <summary>
/// Parsed files keyed by path and a hash of their content, shared across commits so building the index for a new head
/// only parses what changed. Bounded: the oldest entries go first.
/// </summary>
public sealed class ParsedFileCache(int capacity = 50_000)
{
    private readonly Dictionary<(string Path, string Hash), object?> _parsed = [];
    private readonly Queue<(string, string)> _order = new();
    private readonly Lock _gate = new();

    public int Hits { get; private set; }

    public int Misses { get; private set; }

    public object? GetOrParse(string path, string text, Func<string, string, object?> parse)
    {
        (string path, string) key = (path, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text))));
        lock (_gate)
        {
            if (_parsed.TryGetValue(key, out object? hit))
            {
                Hits++;
                return hit;
            }
        }

        object? parsed = parse(path, text);
        lock (_gate)
        {
            Misses++;
            if (_parsed.TryAdd(key, parsed))
            {
                _order.Enqueue(key);
                while (_order.Count > capacity)
                {
                    _parsed.Remove(_order.Dequeue());
                }
            }
        }

        return parsed;
    }
}
