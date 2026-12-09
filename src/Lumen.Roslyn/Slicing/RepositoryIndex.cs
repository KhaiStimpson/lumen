namespace Lumen.Roslyn.Slicing;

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
        Dictionary<string, CSharpFile> csharp = new(StringComparer.Ordinal);
        Dictionary<string, RazorFile> razor = new(StringComparer.Ordinal);
        Dictionary<string, ScriptFile> scripts = new(StringComparer.Ordinal);
        Dictionary<string, WebFormsFile> webForms = new(StringComparer.Ordinal);
        Dictionary<string, StyleFile> styles = new(StringComparer.Ordinal);
        Dictionary<string, BuildConfigFile> buildConfigs = new(StringComparer.Ordinal);
        HashSet<string> all = new(StringComparer.Ordinal);
        List<(string Path, string Text)> toParse = new();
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
#pragma warning disable CA1031 // Parsing arbitrary repository files: whatever one file throws, the others still index.
            catch (Exception)
#pragma warning restore CA1031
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
