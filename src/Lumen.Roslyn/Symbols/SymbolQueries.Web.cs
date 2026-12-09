using Lumen.Roslyn.Symbols.Web;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Roslyn.Symbols;

/// <summary>
/// What a usage search is about: a C# symbol (whose markup usages come with it), or a markup target such as a partial
/// view, an element id, a class, a script name. <see cref="Keys"/> find the markup links that reach it.
/// </summary>
public sealed record UsageSubject(string Signature, CodeSymbolKind Kind, ISymbol? Symbol, IReadOnlyList<string> Keys);

/// <summary>A hover on a markup link: why it goes where it goes and the first lines there.</summary>
public sealed record LinkHover(string Reason, string Preview);

public sealed partial class SymbolQueries
{
    /// <summary>Views, WebForms pages, scripts and stylesheets: navigated through markup links.</summary>
    public static bool IsWebFile(string path) => WebCode.KindOf(path) is WebFileKind.Razor or WebFileKind.WebForms or WebFileKind.Script or WebFileKind.Style;

    /// <summary>True when a view, script or stylesheet is in this side's code (it may still be loading).</summary>
    public async Task<bool> HasWebFileAsync(string path, CancellationToken ct)
    {
        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        return web.File(path) is not null;
    }

    // ---------------------------------------------------------------- file semantics

    private async Task<FileSemantics?> WebFileAsync(string path, CancellationToken ct)
    {
        path = RepoPath.Normalize(path);
        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        if (web.File(path) is not { } file)
        {
            return null;
        }

        List<ClassifiedRun> classified = new List<ClassifiedRun>();
        List<NavigableRun> navigable = await LinkRunsAsync(web, file, ct).ConfigureAwait(false);
        List<OutlineEntry> outline = new List<OutlineEntry>(file.Outline);
        if (web.ProjectionOf(path) is { } projection && workspace.GeneratedDocument(projection.GeneratedPath) is { } generated)
        {
            SourceText text = await generated.GetTextAsync(ct).ConfigureAwait(false);
            SyntaxNode? root = await generated.GetSyntaxRootAsync(ct).ConfigureAwait(false);
            SemanticModel? model = await generated.GetSemanticModelAsync(ct).ConfigureAwait(false);
            SourceText view = SourceText.From(file.Text);
            if (root is not null && model is not null)
            {
                LinePosition? Map(int offset) => projection.ToOriginal(offset) is { } o && o.Path == path ? ToLinePosition(file.Lines, o.Original) : null;
                TextSpan? MapSpan(TextSpan span)
                {
                    if (projection.ToOriginal(span.Start) is not { } start || start.Path != path)
                    {
                        return null;
                    }

                    (string Path, int Original, ProjectionRole Role)? end = span.Length == 0 ? start : projection.ToOriginal(span.End - 1);
                    return end is { } e && e.Path == path && e.Original - start.Original == span.Length - 1 || span.Length == 0 ? new TextSpan(start.Original, span.Length) : null;
                }

                classified = await ClassifyAsync(generated, text, ct, MapSpan, view).ConfigureAwait(false);
                navigable.AddRange(Navigable(model, root, text, ct, Map));

                // @functions members (and @inject properties) as the view's own outline entries.
                List<OutlineEntry> blocks = file.Outline.Where(o => o.Kind == CodeSymbolKind.Class && o.Name.StartsWith('@')).ToList();
                foreach (OutlineEntry entry in Outline(model, root, text, projection.GeneratedPath, ct, Map).Where(e => e.Depth > 0))
                {
                    bool inside = blocks.Any(b => entry.Line >= b.Line && entry.Line <= b.EndLine);
                    outline.Add(entry with { Depth = inside ? 1 : 0 });
                }
            }
        }

        IReadOnlySet<int> changed = change.ChangedLines(path);
        outline = [.. outline
            .Select(o => o with { Changed = changed.Count > 0 && Enumerable.Range(o.Line, Math.Max(1, o.EndLine - o.Line + 1)).Any(changed.Contains) })
            .OrderBy(o => o.Line).ThenBy(o => o.Column)];
        navigable.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));
        string project = workspace.ProjectFor(path) is { } owner ? owner.IsFallback ? CodeWorkspace.FallbackProjectName : owner.File.Name : CodeWorkspace.FallbackProjectName;
        return new FileSemantics(path, project, classified, navigable, outline, file.Folds);
    }

    private static LinePosition ToLinePosition(TextLines lines, int offset)
    {
        (int line, int column) = lines.Position(offset);
        return new LinePosition(line - 1, column);
    }

    /// <summary>A file's links as navigable runs, each with its first target as the place Ctrl+click lands.</summary>
    private async Task<List<NavigableRun>> LinkRunsAsync(WebCode web, WebFile file, CancellationToken ct)
    {
        List<NavigableRun> runs = new List<NavigableRun>();
        Dictionary<string, SymbolPlace?> resolved = new Dictionary<string, SymbolPlace?>(StringComparer.Ordinal);
        foreach (WebLink link in file.Links)
        {
            WebTarget target = link.Targets[0];
            if (!resolved.TryGetValue(target.Key, out SymbolPlace? place))
            {
                resolved[target.Key] = place = await TargetPlaceAsync(web, target, ct).ConfigureAwait(false);
            }

            if (place is null)
            {
                continue;
            }

            runs.Add(new NavigableRun(link.Line, link.Column, link.Length, link.IsSymbol ? NavigationTarget.Source : NavigationTarget.Link, place, link.IsSymbol ? link.Name : link.Reason, "", link.IsSymbol ? link.Kind : place.Kind));
        }

        return runs;
    }

    private async Task<SymbolPlace?> TargetPlaceAsync(WebCode web, WebTarget target, CancellationToken ct) => target switch
    {
        PlaceTarget place => PlaceOf(web, place),
        CSharpTarget cs => await ResolveAsync(cs, ct).ConfigureAwait(false) is { } symbol ? DeclarationPlace(symbol) : null,
        _ => null,
    };

    private async Task<List<SymbolPlace>> TargetPlacesAsync(WebCode web, WebTarget target, CancellationToken ct) => target switch
    {
        PlaceTarget place => [PlaceOf(web, place)],
        CSharpTarget cs => await ResolveAsync(cs, ct).ConfigureAwait(false) is { } symbol ? DeclarationPlaces(symbol) : [],
        _ => [],
    };

    private SymbolPlace PlaceOf(WebCode web, PlaceTarget target)
    {
        TextLines lines = web.File(target.Path)?.Lines ?? new TextLines(web.TextOf(target.Path) ?? "");
        string lineText = lines.LineText(target.Line);
        return new SymbolPlace(target.Path, target.Line, target.Column, target.Length, lineText.Length > MaxLineText ? lineText[..MaxLineText] : lineText, target.Name, target.Kind, "",
            change.InChange(target.Path), change.IsChangedLine(target.Path, target.Line));
    }

    /// <summary>The C# type or member a markup link names, found in its declaring file.</summary>
    private async Task<ISymbol?> ResolveAsync(CSharpTarget target, CancellationToken ct)
    {
        if (workspace.DocumentFor(target.Path) is not { } document
            || await document.GetSyntaxRootAsync(ct).ConfigureAwait(false) is not { } root
            || await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model)
        {
            return null;
        }

        foreach (BaseTypeDeclarationSyntax declaration in root.DescendantNodes(n => n is not (BlockSyntax or ArrowExpressionClauseSyntax)).OfType<BaseTypeDeclarationSyntax>())
        {
            if (model.GetDeclaredSymbol(declaration, ct) is INamedTypeSymbol type && WebCode.QualifiedName(type) == target.QualifiedType)
            {
                return target.Member is null ? type : type.GetMembers(target.Member).FirstOrDefault(m => !m.IsImplicitlyDeclared);
            }
        }

        return null;
    }

    // ---------------------------------------------------------------- Razor C#

    /// <summary>The C# symbols at a view position, through its projection; empty for markup.</summary>
    private async Task<IReadOnlyList<ISymbol>> RazorSymbolsAtAsync(string path, int line, int column, CancellationToken ct)
    {
        if (await RazorPositionAsync(path, line, column, ct).ConfigureAwait(false) is not { } at)
        {
            return [];
        }

        return await SymbolsAtAsync(at.Document, at.Position, at.LineStart, ct).ConfigureAwait(false);
    }

    private async Task<(Document Document, int Position, int LineStart)?> RazorPositionAsync(string path, int line, int column, CancellationToken ct)
    {
        path = RepoPath.Normalize(path);
        if (WebCode.KindOf(path) != WebFileKind.Razor)
        {
            return null;
        }

        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        if (web.File(path) is not { } file || web.ProjectionOf(path) is not { } projection || workspace.GeneratedDocument(projection.GeneratedPath) is not { } document)
        {
            return null;
        }

        int offset = file.Lines.Offset(line, column);
        if (offset < 0 || projection.ToGenerated(path, offset) is not { } generated)
        {
            return null;
        }

        // Look back no further than the mapped span the caret is in.
        int lineStart = projection.ToGenerated(path, file.Lines.Offset(line, 0)) is { } start && start <= generated ? start : generated;
        return (document, generated, lineStart);
    }

    /// <summary>A generated (projection) location as the view's place; null for what the projection wrote itself.</summary>
    private (SymbolPlace Place, ProjectionRole Role)? MappedPlace(SyntaxTree tree, TextSpan span, ISymbol symbol)
    {
        if (workspace.WebIfReady() is not { } web || web.ProjectionAt(tree.FilePath) is not { } projection || projection.ToOriginal(span.Start) is not { } original)
        {
            return null;
        }

        TextLines lines = web.File(original.Path)?.Lines ?? new TextLines(web.TextOf(original.Path) ?? "");
        (int line, int column) = lines.Position(original.Original);
        string lineText = lines.LineText(line);
        int length = Math.Max(0, Math.Min(span.Length, lineText.Length - column));
        return (new SymbolPlace(original.Path, line, column, length, lineText.Length > MaxLineText ? lineText[..MaxLineText] : lineText, Display(symbol), KindOf(symbol), Container(symbol),
            change.InChange(original.Path), change.IsChangedLine(original.Path, line)), original.Role);
    }

    // ---------------------------------------------------------------- definition and hover

    /// <summary>Where a markup link at a position goes, or null when the position isn't on one.</summary>
    private async Task<IReadOnlyList<DefinitionResult>?> WebDefinitionAsync(string path, int line, int column, CancellationToken ct)
    {
        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        if (web.File(path) is not { } file)
        {
            return null;
        }

        if (file.LinkAt(line, column) is { } link)
        {
            List<DefinitionResult> places = new List<DefinitionResult>();
            foreach (WebTarget target in link.Targets)
            {
                places.AddRange((await TargetPlacesAsync(web, target, ct).ConfigureAwait(false)).Select(p => new DefinitionResult(p, false, "")));
            }

            return [.. places.DistinctBy(p => (p.Place.Path, p.Place.Line, p.Place.Column))];
        }

        if (file.DeclarationAt(line, column) is { } declaration)
        {
            return [new DefinitionResult(PlaceOf(web, new PlaceTarget(declaration.Key, path, declaration.Line, declaration.Column, declaration.Length, declaration.Name, declaration.Kind)), false, "")];
        }

        return null;
    }

    /// <summary>A hover on a markup link or a script or stylesheet name; null when the position isn't on one.</summary>
    private async Task<(HoverResult Hover, LinkHover? Link)?> WebHoverAsync(string path, int line, int column, CancellationToken ct)
    {
        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        if (web.File(path) is not { } file)
        {
            return null;
        }

        if (file.LinkAt(line, column) is { } link)
        {
            List<SymbolPlace> places = new List<SymbolPlace>();
            ISymbol? symbol = null;
            foreach (WebTarget target in link.Targets)
            {
                if (target is CSharpTarget cs && symbol is null)
                {
                    symbol = await ResolveAsync(cs, ct).ConfigureAwait(false);
                }

                places.AddRange(await TargetPlacesAsync(web, target, ct).ConfigureAwait(false));
            }

            if (places.Count == 0)
            {
                return null;
            }

            SymbolPlace first = places[0];
            string preview = first.Path.Length > 0 ? web.Preview(first.Path, first.Line) : "";
            if (symbol is not null)
            {
                string signature = Signature(symbol) + (link.Targets.Count > 1 ? $" (+{link.Targets.Count - 1} other{(link.Targets.Count > 2 ? "s" : "")})" : "");
                return (new HoverResult(signature, KindOf(symbol), KindLabel(symbol), DocComments.For(symbol, ct), symbol.ContainingType?.ToDisplayString(ContainerFormat) ?? "",
                    symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : "", "", false, places)
                { SignatureParts = SignatureParts(symbol, signature) },
                    link.IsSymbol ? null : new LinkHover(link.Reason, preview));
            }

            string label = link.IsSymbol ? KindWord(link.Kind) : "link";
            return (new HoverResult(link.IsSymbol ? $"{KindWord(link.Kind)} {link.Name}" : first.Name, link.IsSymbol ? link.Kind : first.Kind, label, DocComment.Empty, "", "", "", false, places)
            {
                SignatureParts = link.IsSymbol ? WordParts(KindWord(link.Kind), link.Name, link.Kind) : [new SignaturePiece(first.Name, NameClassification(first.Kind))],
            },
                new LinkHover(link.IsSymbol ? "" : link.Reason, preview));
        }

        if (file.DeclarationAt(line, column) is { } declaration)
        {
            SymbolPlace place = PlaceOf(web, new PlaceTarget(declaration.Key, path, declaration.Line, declaration.Column, declaration.Length, declaration.Name, declaration.Kind));
            int uses = web.LinksTo(declaration.Key).Count;
            return (new HoverResult(declaration.Detail, declaration.Kind, KindWord(declaration.Kind), DocComment.Empty, "", "", "", false, [place])
            {
                SignatureParts = DeclarationParts(declaration),
            },
                new LinkHover(uses == 0 ? "" : $"{uses} use{(uses == 1 ? "" : "s")} in markup and scripts", web.Preview(path, declaration.Line, 3)));
        }

        return null;
    }

    /// <summary>"function render" or "(parameter) lines": the name coloured as its kind, the rest plain; empty when the detail doesn't hold the name.</summary>
    private static List<SignaturePiece> DeclarationParts(WebDeclaration declaration)
    {
        int at = declaration.Detail.IndexOf(declaration.Name, StringComparison.Ordinal);
        if (at < 0 || declaration.Name.Length == 0)
        {
            return [];
        }

        List<SignaturePiece> pieces = new List<SignaturePiece>();
        if (at > 0)
        {
            string before = declaration.Detail[..at];
            pieces.Add(new SignaturePiece(before, before.TrimEnd().All(char.IsLetter) ? ClassificationTypeNames.Keyword : ""));
        }

        pieces.Add(new SignaturePiece(declaration.Name, NameClassification(declaration.Kind)));
        if (at + declaration.Name.Length < declaration.Detail.Length)
        {
            pieces.Add(new SignaturePiece(declaration.Detail[(at + declaration.Name.Length)..], ""));
        }

        return pieces;
    }

    /// <summary>"function render": the kind word as a keyword and the name in its kind's colour.</summary>
    private static IReadOnlyList<SignaturePiece> WordParts(string word, string name, CodeSymbolKind kind) =>
        [new SignaturePiece(word, ClassificationTypeNames.Keyword), new SignaturePiece(" ", ""), new SignaturePiece(name, NameClassification(kind))];

    /// <summary>The colour a script, markup or stylesheet name takes in a signature.</summary>
    private static string NameClassification(CodeSymbolKind kind) => kind switch
    {
        CodeSymbolKind.Method => ClassificationTypeNames.MethodName,
        CodeSymbolKind.Class => ClassificationTypeNames.ClassName,
        CodeSymbolKind.Parameter => ClassificationTypeNames.ParameterName,
        CodeSymbolKind.Local => ClassificationTypeNames.LocalName,
        CodeSymbolKind.Property => ClassificationTypeNames.PropertyName,
        CodeSymbolKind.Field => ClassificationTypeNames.FieldName,
        _ => ClassificationTypeNames.Identifier,
    };

    private static string KindWord(CodeSymbolKind kind) => kind switch
    {
        CodeSymbolKind.Method => "function",
        CodeSymbolKind.Class => "class",
        CodeSymbolKind.Parameter => "parameter",
        CodeSymbolKind.Local => "variable",
        CodeSymbolKind.Element => "element",
        CodeSymbolKind.StyleRule => "style",
        CodeSymbolKind.File => "file",
        CodeSymbolKind.Section => "section",
        _ => kind.ToString().ToLowerInvariant(),
    };

    // ---------------------------------------------------------------- usages

    /// <summary>What a usage search at a position is about: a C# symbol, a markup link's target, a declaration, or the file.</summary>
    public async Task<UsageSubject?> SubjectAtAsync(string path, int line, int column, CancellationToken ct = default)
    {
        path = RepoPath.Normalize(path);
        if (!IsWebFile(path))
        {
            IReadOnlyList<ISymbol> symbols = await SymbolsAtAsync(path, line, column, ct).ConfigureAwait(false);
            return symbols.Count == 0 ? null : Subject(symbols[0]);
        }

        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        if (web.File(path) is not { } file)
        {
            return null;
        }

        // A declaration first: a stylesheet's class is both the rule and a link to the markup using it.
        List<WebDeclaration> declarations = file.DeclarationsAt(line, column).ToList();
        if (declarations.Count > 0)
        {
            return new UsageSubject(declarations[0].Detail, declarations[0].Kind, null, [.. declarations.Select(d => d.Key).Distinct(StringComparer.Ordinal)]);
        }

        if (file.LinkAt(line, column) is { } link)
        {
            if (link.Targets.OfType<CSharpTarget>().FirstOrDefault() is { } cs && await ResolveAsync(cs, ct).ConfigureAwait(false) is { } symbol)
            {
                return Subject(symbol);
            }

            WebTarget first = link.Targets[0];
            string name = first is PlaceTarget p ? p.Name : link.Name;
            CodeSymbolKind kind = first is PlaceTarget k ? k.Kind : CodeSymbolKind.Unknown;

            // A script name's usages include what it is exported as (a namespace member).
            List<string> keys = link.Targets.Select(t => t.Key).ToList();
            foreach (PlaceTarget target in link.Targets.OfType<PlaceTarget>())
            {
                if (web.File(target.Path) is { } declaring)
                {
                    keys.AddRange(declaring.DeclarationsAt(target.Line, target.Column).Select(d => d.Key));
                }
            }

            return new UsageSubject(name, kind, null, [.. keys.Distinct(StringComparer.Ordinal)]);
        }

        IReadOnlyList<ISymbol> razorSymbols = await RazorSymbolsAtAsync(path, line, column, ct).ConfigureAwait(false);
        if (razorSymbols.Count > 0)
        {
            return Subject(razorSymbols[0]);
        }

        // Anywhere else in the file: the file itself (who renders, loads, links or imports it).
        return new UsageSubject(System.IO.Path.GetFileName(path), CodeSymbolKind.File, null, [WebCode.FileKey(path)]);
    }

    private static UsageSubject Subject(ISymbol symbol) =>
        new(Signature(symbol), KindOf(symbol), symbol, WebCode.CSharpKey(symbol) is { } key ? [key] : []);

    /// <summary>The usages of a subject: Roslyn's for a C# symbol plus the markup that reaches it; the markup links for the rest.</summary>
    public async Task<IReadOnlyList<Usage>> UsagesAsync(UsageSubject subject, UsageSearch search, IProgress<UsageProgress>? progress, CancellationToken ct = default)
    {
        if (subject.Symbol is { } symbol)
        {
            return search switch
            {
                UsageSearch.References => await ReferencesAsync(symbol, progress, ct).ConfigureAwait(false),
                UsageSearch.Implementations => await ImplementationsAsync(symbol, progress, ct).ConfigureAwait(false),
                UsageSearch.Callers => await CallersAsync(symbol, progress, ct).ConfigureAwait(false),
                _ => Bases(symbol, progress),
            };
        }

        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        List<Usage> usages = WebUsages(web, subject.Keys, definitionsOnly: search != UsageSearch.References);
        progress?.Report(new UsageProgress(usages, 1, 1));
        return usages;
    }

    /// <summary>The usage search the engine runs: the subject at a position and its usages; null when there's nothing there.</summary>
    public async Task<(UsageSubject Subject, IReadOnlyList<Usage> Usages)?> SearchUsagesAsync(
        string path, int line, int column, UsageSearch search, IProgress<UsageProgress>? progress, CancellationToken ct = default)
    {
        UsageSubject? subject = await SubjectAtAsync(path, line, column, ct).ConfigureAwait(false);
        return subject is null ? null : (subject, await UsagesAsync(subject, search, progress, ct).ConfigureAwait(false));
    }

    /// <summary>Markup links reaching any of <paramref name="keys"/>, and the markup declarations behind them.</summary>
    private List<Usage> WebUsages(WebCode web, IReadOnlyList<string> keys, bool definitionsOnly = false)
    {
        List<Usage> usages = new List<Usage>();
        foreach (string key in keys)
        {
            foreach ((string path, WebDeclaration declaration) in web.DeclarationsOf(key))
            {
                usages.Add(new Usage(PlaceOf(web, new PlaceTarget(key, path, declaration.Line, declaration.Column, declaration.Length, declaration.Name, declaration.Kind)), UsageKind.Definition, declaration.Detail));
            }

            if (key.StartsWith("file:", StringComparison.Ordinal) && web.File(key[5..]) is not null)
            {
                usages.Add(new Usage(PlaceOf(web, WebCode.FileTarget(key[5..])), UsageKind.Definition, System.IO.Path.GetFileName(key[5..])));
            }

            if (definitionsOnly)
            {
                continue;
            }

            foreach ((string path, WebLink link) in web.LinksTo(key))
            {
                SymbolPlace place = PlaceOf(web, new PlaceTarget(key, path, link.Line, link.Column, link.Length, link.Name, link.Kind));
                usages.Add(new Usage(place, link.Usage, link.IsSymbol ? System.IO.Path.GetFileName(path) : link.Reason));
            }
        }

        return Distinct(usages);
    }

    /// <summary>Markup reaching a C# symbol (forms and AJAX calls to a handler, elements using a tag helper…), once the web side is built.</summary>
    private async Task<List<Usage>> MarkupUsagesAsync(ISymbol symbol, CancellationToken ct)
    {
        if (WebCode.CSharpKey(symbol) is not { } key)
        {
            return [];
        }

        WebCode web = await workspace.WebAsync(ct).ConfigureAwait(false);
        return [.. WebUsages(web, [key]).Where(u => u.Kind != UsageKind.Definition)];
    }

    /// <summary>The kind a reference in a view's projection is: <c>@model</c> and <c>@inject</c> say how the view uses the type.</summary>
    private static UsageKind RazorUsageKind(ProjectionRole role, UsageKind kind) => role is ProjectionRole.Model or ProjectionRole.Inject or ProjectionRole.Inherits ? UsageKind.ViewModel : kind;

    /// <summary>Counts for a member lens: references in source (views' C# mapped back) plus markup links.</summary>
    private async Task<(int References, int Outside)> CountReferencesAsync(ISymbol symbol, CancellationToken ct)
    {
        IEnumerable<ReferencedSymbol> references = await SymbolFinder.FindReferencesAsync(symbol, workspace.Solution, ct).ConfigureAwait(false);
        HashSet<(string Path, int Line, int Column)> places = new HashSet<(string Path, int Line, int Column)>();
        foreach (ReferenceLocation location in references.SelectMany(r => r.Locations).Where(l => !l.IsImplicit && l.Location.IsInSource))
        {
            if (Place(location.Location, symbol) is { } place)
            {
                places.Add((place.Path, place.Line, place.Column));
            }
        }

        foreach (Usage usage in await MarkupUsagesAsync(symbol, ct).ConfigureAwait(false))
        {
            places.Add((usage.Place.Path, usage.Place.Line, usage.Place.Column));
        }

        return (places.Count, places.Count(p => !change.InChange(p.Path)));
    }
}
