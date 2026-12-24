using Lumen.Code.Slicing.Links;
using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.Slicing;

/// <summary>Every file the slicer reads: C#, Razor, scripts and WebForms markup, parsed once per head.</summary>
public sealed class RepositoryIndex
{
    private readonly Dictionary<string, List<TypeInfo>> _bySimpleName = new(StringComparer.Ordinal);
    private readonly Lazy<ScriptModules> _modules;
    private readonly Lazy<ApiEndpoints> _endpoints;

    public RepositoryIndex(
        IReadOnlyDictionary<string, CSharpFile> csharp,
        IReadOnlyDictionary<string, RazorFile> razor,
        IReadOnlyDictionary<string, ScriptFile> scripts,
        IReadOnlyDictionary<string, WebFormsFile> webForms,
        IReadOnlySet<string> allPaths,
        IReadOnlyDictionary<string, StyleFile>? styles = null,
        IReadOnlyDictionary<string, BuildConfigFile>? buildConfigs = null,
        IReadOnlyDictionary<string, TypeScriptFile>? typeScript = null,
        IReadOnlyDictionary<string, string>? moduleConfigs = null)
    {
        CSharp = csharp;
        Razor = razor;
        Scripts = scripts;
        WebForms = webForms;
        AllPaths = allPaths;
        Styles = styles ?? new Dictionary<string, StyleFile>();
        BuildConfigs = buildConfigs ?? new Dictionary<string, BuildConfigFile>();
        TypeScript = typeScript ?? new Dictionary<string, TypeScriptFile>();
        _modules = new Lazy<ScriptModules>(() => new ScriptModules(TypeScript, moduleConfigs ?? new Dictionary<string, string>(), AllPaths));
        _endpoints = new Lazy<ApiEndpoints>(() => new ApiEndpoints(this));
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

    /// <summary>TypeScript, TSX and JSX. Plain JavaScript is in <see cref="Scripts"/>.</summary>
    public IReadOnlyDictionary<string, TypeScriptFile> TypeScript { get; }

    /// <summary>TypeScript files that should have been read and weren't: their links are missing.</summary>
    public int UnreadTypeScript { get; internal init; }

    internal ScriptModules Modules => _modules.Value;

    internal ApiEndpoints ApiEndpoints => _endpoints.Value;

    public IReadOnlySet<string> AllPaths { get; }

    public IReadOnlyList<string> GlobalUsings { get; }

    public IEnumerable<TypeInfo> Types => CSharp.Values.SelectMany(f => f.Types);

    public IReadOnlyList<TypeInfo> Named(string simpleName) => _bySimpleName.TryGetValue(simpleName, out List<TypeInfo>? list) ? list : [];

    /// <summary>Files larger than this (about 2 MB) are generated or bundled, not read for links.</summary>
    public const int MaxIndexedChars = 2_000_000;

    private const int FilesPerPart = 1_000;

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

        return IsBuildConfig(p) || TypeScriptSource.IsTypeScript(p) || ModuleResolver.IsConfig(p) || Path.GetExtension(p).ToLowerInvariant() is ".cs" or ".cshtml" or ".js" or ".mjs" or ".aspx" or ".ascx" or ".master" or ".css" or ".scss" or ".sass" or ".less";
    }

    public static bool IsTypeScript(string path) => TypeScriptSource.IsTypeScript(path);

    internal static bool IsBuildConfig(string path) => Path.GetFileName(path).ToLowerInvariant() is "bundleconfig.json" or "compilerconfig.json";

    /// <summary>Parses files; a file that can't be read is left out rather than failing the whole index.</summary>
    public static RepositoryIndex Build(IEnumerable<KeyValuePair<string, string>> files) => Build(files, cache: null);

    /// <summary>
    /// Parses files, reusing <paramref name="cache"/>'s parse of any file whose path and content are unchanged, so a new
    /// commit only re-reads what it changed. <paramref name="missing"/> TypeScript files had no text to give.
    /// </summary>
    public static RepositoryIndex Build(IEnumerable<KeyValuePair<string, string>> files, ParsedFileCache? cache, int missing = 0, CancellationToken cancellationToken = default)
    {
        RepositoryIndexBuilder builder = new(cache);

        // Navigation keeps its texts packed and unpacks each as it is read here: only one part is unpacked at a time.
        foreach (KeyValuePair<string, string>[] part in files.Chunk(FilesPerPart))
        {
            builder.Add(part, cancellationToken);
        }

        return builder.Build(missing);
    }
}
