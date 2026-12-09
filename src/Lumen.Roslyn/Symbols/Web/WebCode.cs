using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using Lumen.Roslyn.Slicing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Roslyn.Symbols.Web;

/// <summary>How many links of one kind were found, and how they resolved (for the anonymized report).</summary>
public sealed record LinkResolutionCounts(int Resolved, int Ambiguous, int Unresolved);

/// <summary>Markup link figures for a side: per link kind, and how many views got a C# projection.</summary>
public sealed record WebStats(
    IReadOnlyDictionary<string, LinkResolutionCounts> Links,
    int Views,
    int ViewsProjected,
    int Scripts,
    int ScriptsParsed,
    int Stylesheets,
    TimeSpan BuildTime)
{
    /// <summary>Files that couldn't be read for navigation, each "path: exception": for local diagnosis only, never in a report.</summary>
    public IReadOnlyList<string> Problems { get; init; } = [];

    /// <summary>Links that resolved to nothing, each "Kind: name (path:line)": for local diagnosis only, never in a report.</summary>
    public IReadOnlyList<string> UnresolvedLinks { get; init; } = [];
}

/// <summary>
/// One side's views, scripts and stylesheets as navigation: every link the slicer's resolver
/// knows, located to the column; the C# projection of each Razor view, added to its project's compilation; script and
/// stylesheet names; outlines and folds; and the reverse index that lets a usage search on C# or markup list the markup
/// that reaches it. Built once per side, in the background, after the C# workspace; nothing in the repository is run.
/// </summary>
internal sealed partial class WebCode
{
    /// <summary>More candidates than this for an id, a global or a built URL is ambiguous: no link rather than a guess.</summary>
    private const int MaxCandidates = 3;

    /// <summary>A class used in more places than this links to its rules, but its rules don't list every use as a definition.</summary>
    private const int MaxClassTargets = 20;

    private readonly Dictionary<string, WebFile> _files = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Path, WebLink Link)>> _linksTo = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<(string Path, WebDeclaration Declaration)>> _declarations = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RazorProjection> _projections = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RazorProjection> _byGenerated = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int[]> _counts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _texts;
    private readonly ConcurrentBag<string> _problems = [];
    private readonly ConcurrentBag<string> _unresolved = [];

    private WebCode(Dictionary<string, string> texts) => _texts = texts;

    public static WebCode Empty { get; } = new(new Dictionary<string, string>(StringComparer.Ordinal));

    public WebStats Stats { get; private set; } = new(new Dictionary<string, LinkResolutionCounts>(), 0, 0, 0, 0, 0, TimeSpan.Zero);


    /// <summary>Files that couldn't be read for navigation, each "path: exception" (for local diagnosis, never a report).</summary>
    public IReadOnlyCollection<string> Problems => _problems;

    public WebFile? File(string path) => _files.GetValueOrDefault(RepoPath.Normalize(path));

    public RazorProjection? ProjectionOf(string viewPath) => _projections.GetValueOrDefault(RepoPath.Normalize(viewPath));

    public RazorProjection? ProjectionAt(string generatedPath) => _byGenerated.GetValueOrDefault(RepoPath.Normalize(generatedPath));

    public IEnumerable<RazorProjection> Projections => _projections.Values;

    public IReadOnlyList<(string Path, WebLink Link)> LinksTo(string key) => _linksTo.TryGetValue(key, out List<(string Path, WebLink Link)>? links) ? links : [];

    public IReadOnlyList<(string Path, WebDeclaration Declaration)> DeclarationsOf(string key) => _declarations.TryGetValue(key, out List<(string Path, WebDeclaration Declaration)>? found) ? found : [];

    public string? TextOf(string path) => _texts.GetValueOrDefault(path);

    /// <summary>A few lines of a file from <paramref name="line"/>, for a hover's preview.</summary>
    public string Preview(string path, int line, int count = 6)
    {
        if (TextOf(path) is not { } text)
        {
            return "";
        }

        TextLines lines = new TextLines(text);
        int from = Math.Max(1, line);
        return string.Join('\n', Enumerable.Range(from, Math.Max(0, Math.Min(count, lines.Count - from + 1))).Select(lines.LineText)).TrimEnd();
    }

    /// <summary>The key a C# type or member is known by in markup links.</summary>
    public static string CSharpKey(string qualifiedType, string? member = null) => "cs:" + qualifiedType + (member is null ? "" : "." + member);

    /// <summary>The keys markup could reach a C# symbol by: the type, or the member by its containing type and name.</summary>
    public static string? CSharpKey(ISymbol symbol) => symbol switch
    {
        INamedTypeSymbol type => CSharpKey(QualifiedName(type)),
        IMethodSymbol or IPropertySymbol or IFieldSymbol or IEventSymbol when symbol.ContainingType is { } owner => CSharpKey(QualifiedName(owner), symbol.Name),
        _ => null,
    };

    /// <summary>"Shop.Web.Pages.Orders.EditModel.InputModel", as the slicer's index names types (no type parameters).</summary>
    public static string QualifiedName(INamedTypeSymbol type)
    {
        List<string> names = new List<string>();
        for (INamedTypeSymbol t = type; t is not null; t = t.ContainingType)
        {
            names.Add(t.Name);
        }

        names.Reverse();
        string ns = type.ContainingNamespace is { IsGlobalNamespace: false } n ? n.ToDisplayString() + "." : "";
        return ns + string.Join('.', names);
    }

    public static string FileKey(string path) => "file:" + path;

    public static PlaceTarget FileTarget(string path) => new(FileKey(path), path, 1, 0, 0, System.IO.Path.GetFileName(path), CodeSymbolKind.File);

    private void Unresolved(string kind, string path, int line, string name)
    {
        if (_unresolved.Count < 2000)
        {
            _unresolved.Add($"{kind}: {name} ({path}:{line})");
        }
    }

    private void Count(string kind, int targets)
    {
        int[] counts = _counts.GetOrAdd(kind, _ => new int[3]);
        lock (counts)
        {
            counts[targets == 1 ? 0 : targets > 1 ? 1 : 2]++;
        }
    }

    // ---------------------------------------------------------------- building

    /// <summary>Builds the web side of <paramref name="workspace"/>; the views' projections are added to its projects.</summary>
    public static async Task<WebCode> BuildAsync(CodeWorkspace workspace, CancellationToken ct)
    {
        Stopwatch watch = Stopwatch.StartNew();
        Dictionary<string, string> texts = new Dictionary<string, string>(workspace.WebTexts, StringComparer.Ordinal);
        foreach ((string path, string text) in workspace.SourceTexts)
        {
            texts[path] = text;
        }

        WebCode web = new WebCode(texts);
        RepositoryIndex index = RepositoryIndex.Build(workspace.AllPaths.Select(p => KeyValuePair.Create(p, texts.GetValueOrDefault(p) ?? "")));
        ct.ThrowIfCancellationRequested();
        LinkGraph graph = LinkResolver.Build(index);
        LinkResolver.Navigator nav = new LinkResolver.Navigator(index);
        ct.ThrowIfCancellationRequested();

        Dictionary<(string, string), RazorAttributeKind> attributeKinds = await TagHelperAttributesAsync(workspace, index, ct).ConfigureAwait(false);
        RazorAttributeKind AttributeKind(string element, string attribute) =>
            attributeKinds.TryGetValue((element, attribute), out RazorAttributeKind kind) || attributeKinds.TryGetValue(("*", attribute), out kind) ? kind : RazorDocument.DefaultAttributeKind(element, attribute);

        // Phase 1: parse every web file.
        ConcurrentDictionary<string, RazorDocument> razor = new ConcurrentDictionary<string, RazorDocument>(StringComparer.Ordinal);
        ConcurrentDictionary<string, ScriptModel> scripts = new ConcurrentDictionary<string, ScriptModel>(StringComparer.Ordinal);
        ConcurrentDictionary<string, StyleModel> styles = new ConcurrentDictionary<string, StyleModel>(StringComparer.Ordinal);
        Parallel.ForEach(texts.Where(kv => RepositoryIndex.IsIndexed(kv.Key)), new ParallelOptions { CancellationToken = ct }, kv =>
        {
            (string path, string text) = kv;
            try
            {
                switch (KindOf(path))
                {
                    case WebFileKind.Razor:
                        razor[path] = RazorDocument.Parse(text, AttributeKind);
                        break;
                    case WebFileKind.WebForms:
                        razor[path] = RazorDocument.Parse(text);
                        break;
                    case WebFileKind.Script when !(index.Scripts.TryGetValue(path, out ScriptFile? file) && file.IsVendored):
                        scripts[path] = ScriptModel.Analyze(text, 0, text.Length);
                        break;
                    case WebFileKind.Style:
                        string extension = System.IO.Path.GetExtension(path).ToLowerInvariant();
                        styles[path] = StyleModel.Analyze(text, extension is ".scss" or ".sass", extension == ".less");
                        break;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // A file that can't be read for navigation simply has none.
                web._problems.Add($"{path}: {ex.GetType().Name}: {ex.Message}");
            }
        });

        // Inline scripts in views and WebForms pages: the view's own positions, Razor masked out.
        Dictionary<string, List<ScriptModel>> inline = new Dictionary<string, List<ScriptModel>>(StringComparer.Ordinal);
        foreach ((string path, RazorDocument document) in razor)
        {
            foreach (RazorElement element in document.Elements.Where(e => e.Name.Equals("script", StringComparison.OrdinalIgnoreCase) && e.RawContent.Start >= 0 && e.Attribute("src") is null && e.RawContent.Length > 0))
            {
                string masked = MaskRazor(document, element.RawContent.Start, element.RawContent.Length);
                ScriptModel model = ScriptModel.Analyze(masked, element.RawContent.Start, element.RawContent.Length);
                if (!inline.TryGetValue(path, out List<ScriptModel>? list))
                {
                    inline[path] = list = [];
                }

                list.Add(model);
            }
        }

        // Phase 2: the views' C# projections, added to their projects.
        int projected = web.Project(workspace, index, nav, razor);

        // Phase 3: what links need across files.
        Context context = new Context(web, workspace, index, graph, nav, razor, scripts, styles, inline);

        // Phase 4: every file's links, declarations, outline and folds.
        foreach (string path in texts.Keys.Order(StringComparer.Ordinal))
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                WebFile? file = context.FileFor(path);
                if (file is not null)
                {
                    web._files[path] = file;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                web._problems.Add($"{path}: {ex.GetType().Name}: {ex.Message}");
            }
        }

        // Phase 5: the reverse index.
        foreach (WebFile file in web._files.Values)
        {
            foreach (WebLink link in file.Links.Where(l => l.IsUsage))
            {
                foreach (string key in link.Targets.Select(t => t.Key).Distinct(StringComparer.Ordinal))
                {
                    if (!web._linksTo.TryGetValue(key, out List<(string Path, WebLink Link)>? list))
                    {
                        web._linksTo[key] = list = [];
                    }

                    list.Add((file.Path, link));
                }
            }

            foreach (WebDeclaration declaration in file.Declarations)
            {
                if (!web._declarations.TryGetValue(declaration.Key, out List<(string Path, WebDeclaration Declaration)>? list))
                {
                    web._declarations[declaration.Key] = list = [];
                }

                list.Add((file.Path, declaration));
            }
        }

        web.Stats = new WebStats(
            web._counts.ToDictionary(kv => kv.Key, kv => new LinkResolutionCounts(kv.Value[0], kv.Value[1], kv.Value[2]), StringComparer.Ordinal),
            razor.Keys.Count(p => KindOf(p) == WebFileKind.Razor),
            projected,
            scripts.Count,
            scripts.Values.Count(s => s.Parsed),
            styles.Count,
            watch.Elapsed)
        {
            Problems = [.. web._problems],
            UnresolvedLinks = [.. web._unresolved.Order(StringComparer.Ordinal)],
        };
        return web;
    }

    public static WebFileKind? KindOf(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".cshtml" => WebFileKind.Razor,
        ".aspx" or ".ascx" or ".master" => WebFileKind.WebForms,
        ".js" or ".mjs" => WebFileKind.Script,
        ".css" or ".scss" or ".sass" or ".less" => WebFileKind.Style,
        ".cs" => WebFileKind.CSharp,
        _ => null,
    };

    /// <summary>The view's text with every piece of Razor in a script replaced by underscores, so JavaScript parses it.</summary>
    private static string MaskRazor(RazorDocument document, int start, int length)
    {
        char[] text = document.Text.ToCharArray();
        int end = start + length;
        foreach ((int s, int l) in document.CSharpSpans)
        {
            if (s < start || s >= end)
            {
                continue;
            }

            int from = s;
            while (from > start && from > s - 2 && text[from - 1] is '@' or '(' or '{')
            {
                from--;
            }

            int to = Math.Min(end, s + l);
            if (to < end && text[to] is ')' or '}' && document.Text.AsSpan(from, s - from).IndexOfAny('(', '{') >= 0)
            {
                to++;
            }

            for (int k = from; k < to; k++)
            {
                if (text[k] is not ('\n' or '\r'))
                {
                    text[k] = '_';
                }
            }
        }

        // A Razor comment or a stray transition: blank the @ itself.
        for (int k = start; k < end; k++)
        {
            if (text[k] == '@' && k + 1 < end && text[k + 1] == '*')
            {
                int close = document.Text.IndexOf("*@", k + 2, StringComparison.Ordinal);
                int stop = close < 0 || close + 2 > end ? end : close + 2;
                for (int m = k; m < stop; m++)
                {
                    if (text[m] is not ('\n' or '\r'))
                    {
                        text[m] = ' ';
                    }
                }
            }
        }

        return new string(text);
    }

    // ---------------------------------------------------------------- projections

    /// <summary>Writes each view's projection and adds it to the project that owns the view; returns how many were added.</summary>
    private int Project(CodeWorkspace workspace, RepositoryIndex index, LinkResolver.Navigator nav, ConcurrentDictionary<string, RazorDocument> razor)
    {
        List<(ProjectId Project, string Path, string Text)> added = new List<(ProjectId Project, string Path, string Text)>();
        foreach ((string path, RazorDocument document) in razor.Where(kv => KindOf(kv.Key) == WebFileKind.Razor).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            if (workspace.ProjectFor(path) is not { } owner || workspace.FlavorOf(owner.Id) is not { } flavor)
            {
                continue;
            }

            try
            {
                List<(string p, RazorDocument)> imports = nav.AppliesTo(path, "_ViewImports.cshtml").Where(razor.ContainsKey).Select(p => (p, razor[p])).ToList();
                string ns = index.Razor.TryGetValue(path, out RazorFile? file) ? nav.Names.RazorScope(file).Namespace : "";
                string relative = owner.File.Directory.Length == 0 ? path : path[(owner.File.Directory.Length + 1)..];
                string generated = (owner.File.Directory.Length == 0 ? "" : owner.File.Directory + "/") + RazorProjection.GeneratedFolder + relative + ".g.cs";
                RazorProjection projection = RazorProjection.Write(new RazorProjection.Input(path, document, imports, ns, file?.PageRoute is not null, flavor, generated));
                _projections[path] = projection;
                _byGenerated[generated] = projection;
                added.Add((owner.Id, generated, projection.Text));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or IndexOutOfRangeException)
            {
            }
        }

        workspace.AddGeneratedDocuments(added);
        return added.Count;
    }

    /// <summary>
    /// Attributes of the repository's own tag helpers whose values are C#: a <c>ModelExpression</c> property
    /// (<c>asp-for</c>-style) or any type but string. Read from syntax: the attribute name is
    /// <c>[HtmlAttributeName("x")]</c> or the property's name in kebab case, the element is the class's
    /// <c>[HtmlTargetElement("tag")]</c> or its name without "TagHelper".
    /// </summary>
    private static async Task<Dictionary<(string, string), RazorAttributeKind>> TagHelperAttributesAsync(CodeWorkspace workspace, RepositoryIndex index, CancellationToken ct)
    {
        Dictionary<(string, string), RazorAttributeKind> kinds = new Dictionary<(string, string), RazorAttributeKind>();
        foreach (Slicing.TypeInfo type in index.Types.Where(t => t.DerivesFrom("TagHelper")))
        {
            if (workspace.DocumentFor(type.Path) is not { } document || await document.GetSyntaxRootAsync(ct).ConfigureAwait(false) is not { } root)
            {
                continue;
            }

            ClassDeclarationSyntax? declaration = root.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(c => c.Identifier.ValueText == type.SimpleName);
            if (declaration is null)
            {
                continue;
            }

            List<string> elements = type.AttributeText.Where(a => a.StartsWith("HtmlTargetElement", StringComparison.Ordinal))
                .Select(a => System.Text.RegularExpressions.Regex.Match(a, @"^HtmlTargetElement\s*\(\s*""(?<t>[^""]+)""") is { Success: true } m ? m.Groups["t"].Value.ToLowerInvariant() : "*")
                .DefaultIfEmpty(Kebab(type.SimpleName.EndsWith("TagHelper", StringComparison.Ordinal) ? type.SimpleName[..^"TagHelper".Length] : type.SimpleName))
                .ToList();
            foreach (PropertyDeclarationSyntax property in declaration.Members.OfType<PropertyDeclarationSyntax>().Where(p => p.Modifiers.Any(m => m.ValueText == "public")))
            {
                if (property.AttributeLists.SelectMany(l => l.Attributes).Any(a => a.Name.ToString() is "HtmlAttributeNotBound" or "HtmlAttributeNotBoundAttribute" or "ViewContext"))
                {
                    continue;
                }

                ExpressionSyntax? named = property.AttributeLists.SelectMany(l => l.Attributes)
                    .FirstOrDefault(a => a.Name.ToString() is "HtmlAttributeName" or "HtmlAttributeNameAttribute")?.ArgumentList?.Arguments.FirstOrDefault()?.Expression;
                string name = named is LiteralExpressionSyntax literal ? literal.Token.ValueText : Kebab(property.Identifier.ValueText);
                string typeName = property.Type.ToString().TrimEnd('?');
                RazorAttributeKind kind = typeName is "ModelExpression" or "Microsoft.AspNetCore.Mvc.ViewFeatures.ModelExpression" ? RazorAttributeKind.ModelExpression
                    : typeName is "string" or "String" or "System.String" ? RazorAttributeKind.Markup
                    : RazorAttributeKind.Expression;
                foreach (string element in elements)
                {
                    kinds[(element, name.ToLowerInvariant())] = kind;
                }
            }
        }

        return kinds;
    }

    /// <summary>"CurrencyInput" → "currency-input", as Razor names tag helpers and their attributes.</summary>
    public static string Kebab(string pascal)
    {
        StringBuilder text = new System.Text.StringBuilder();
        for (int i = 0; i < pascal.Length; i++)
        {
            char c = pascal[i];
            if (char.IsUpper(c) && i > 0 && (char.IsLower(pascal[i - 1]) || (i + 1 < pascal.Length && char.IsLower(pascal[i + 1]))))
            {
                text.Append('-');
            }

            text.Append(char.ToLowerInvariant(c));
        }

        return text.ToString();
    }
}
