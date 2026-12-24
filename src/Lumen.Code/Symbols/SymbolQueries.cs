using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.FindSymbols;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Code.Symbols;

/// <summary>
/// Questions about the code in a <see cref="CodeWorkspace"/>. Every location is a
/// <see cref="SymbolPlace"/> marked against the review's <see cref="SymbolChange"/>. Positions follow the spec: 1-based
/// lines, 0-based UTF-16 columns. Null means "nothing there" (no document, no symbol at that position).
/// </summary>
public sealed partial class SymbolQueries(CodeWorkspace workspace, SymbolChange change)
{
    private const int MaxLineText = 400;

    private readonly CodeSolution _code = workspace.Code;

    /// <summary>"GetInvoices(DateOnly, DateOnly)", "InvoiceService", "count".</summary>
    public static readonly SymbolDisplayFormat NameFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameOnly,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeExplicitInterface,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeParamsRefOut,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers);

    /// <summary>"Task&lt;int&gt; OrderService.SaveAsync(Order order, CancellationToken ct = default)", as Visual Studio's quick info writes it.</summary>
    public static readonly SymbolDisplayFormat SignatureFormat = Signature(SymbolDisplayTypeQualificationStyle.NameAndContainingTypes);

    /// <summary>Types are shown with their namespace: "class Shop.Web.Services.InvoiceService".</summary>
    private static readonly SymbolDisplayFormat TypeSignatureFormat = Signature(SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces);

    private static SymbolDisplayFormat Signature(SymbolDisplayTypeQualificationStyle qualification) => new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: qualification,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters | SymbolDisplayGenericsOptions.IncludeVariance | SymbolDisplayGenericsOptions.IncludeTypeConstraints,
        memberOptions: SymbolDisplayMemberOptions.IncludeParameters | SymbolDisplayMemberOptions.IncludeType | SymbolDisplayMemberOptions.IncludeContainingType
            | SymbolDisplayMemberOptions.IncludeModifiers | SymbolDisplayMemberOptions.IncludeRef | SymbolDisplayMemberOptions.IncludeExplicitInterface | SymbolDisplayMemberOptions.IncludeConstantValue,
        kindOptions: SymbolDisplayKindOptions.IncludeMemberKeyword | SymbolDisplayKindOptions.IncludeTypeKeyword | SymbolDisplayKindOptions.IncludeNamespaceKeyword,
        propertyStyle: SymbolDisplayPropertyStyle.ShowReadWriteDescriptor,
        parameterOptions: SymbolDisplayParameterOptions.IncludeType | SymbolDisplayParameterOptions.IncludeName | SymbolDisplayParameterOptions.IncludeDefaultValue
            | SymbolDisplayParameterOptions.IncludeParamsRefOut | SymbolDisplayParameterOptions.IncludeExtensionThis,
        localOptions: SymbolDisplayLocalOptions.IncludeType | SymbolDisplayLocalOptions.IncludeConstantValue | SymbolDisplayLocalOptions.IncludeRef,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes | SymbolDisplayMiscellaneousOptions.EscapeKeywordIdentifiers
            | SymbolDisplayMiscellaneousOptions.IncludeNullableReferenceTypeModifier | SymbolDisplayMiscellaneousOptions.UseErrorTypeSymbolName);

    private static readonly SymbolDisplayFormat ContainerFormat = new(
        globalNamespaceStyle: SymbolDisplayGlobalNamespaceStyle.Omitted,
        typeQualificationStyle: SymbolDisplayTypeQualificationStyle.NameAndContainingTypesAndNamespaces,
        genericsOptions: SymbolDisplayGenericsOptions.IncludeTypeParameters,
        miscellaneousOptions: SymbolDisplayMiscellaneousOptions.UseSpecialTypes);

    private static readonly ImmutableHashSet<string> Additive = [.. ClassificationTypeNames.AdditiveTypeNames];

    public CodeWorkspace Workspace => workspace;

    public SymbolChange Change => change;

    // File semantics

    /// <summary>Classification, navigable spans, outline and folds for one file; null when the file isn't in the workspace.</summary>
    public async Task<FileSemantics?> FileAsync(string path, CancellationToken ct = default)
    {
        if (IsTypeScript(path))
        {
            return await TypeScriptFileAsync(RepoPath.Normalize(path), ct).ConfigureAwait(false);
        }

        if (IsWebFile(path))
        {
            return await WebFileAsync(path, ct).ConfigureAwait(false);
        }

        Document? document = _code.DocumentFor(path);
        if (document is null)
        {
            return null;
        }

        SourceText text = await document.GetTextAsync(ct).ConfigureAwait(false);
        SyntaxNode? root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        if (root is null || model is null)
        {
            return null;
        }

        List<ClassifiedRun> classified = await ClassifyAsync(document, text, ct).ConfigureAwait(false);
        List<NavigableRun> navigable = Navigable(model, root, text, ct);
        if (workspace.WebIfReady() is { } web && web.File(path) is { } links)
        {
            // RedirectToPage("/X"), Url.Page, Partial("_X"), ViewComponent("X"): links into markup.
            navigable.AddRange(await LinkRunsAsync(web, links, ct).ConfigureAwait(false));
            navigable.Sort((a, b) => a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));
        }

        List<OutlineEntry> outline = Outline(model, root, text, path, ct);
        List<FoldRun> folds = Folds(root, text);
        return new FileSemantics(RepoPath.Normalize(path), document.Project.Name, classified, navigable, outline, folds);
    }

    private static async Task<List<ClassifiedRun>> ClassifyAsync(Document document, SourceText text, CancellationToken ct, Func<TextSpan, TextSpan?>? map = null, SourceText? target = null)
    {
        IEnumerable<ClassifiedSpan> spans = await Classifier.GetClassifiedSpansAsync(document, new TextSpan(0, text.Length), ct).ConfigureAwait(false);
        List<ClassifiedRun> runs = new();
        foreach (IGrouping<TextSpan, ClassifiedSpan> group in spans.Where(s => s.ClassificationType != ClassificationTypeNames.WhiteSpace).GroupBy(s => s.TextSpan).OrderBy(g => g.Key.Start))
        {
            string? primary = group.Select(s => s.ClassificationType).FirstOrDefault(t => !Additive.Contains(t));
            if (primary is null)
            {
                continue;
            }

            List<string> modifiers = group.Select(s => s.ClassificationType).Where(Additive.Contains).Distinct().ToList();

            // One run per line, so the app can paint line by line (a verbatim string or a block comment spans several).
            TextSpan span = group.Key;
            if (map is not null)
            {
                // A view's C#: only what its projection copied from the view, at the view's own positions.
                if (map(span) is not { } mapped)
                {
                    continue;
                }

                span = mapped;
            }

            text = target ?? text;
            int start = text.Lines.GetLineFromPosition(span.Start).LineNumber;
            int end = text.Lines.GetLineFromPosition(Math.Max(span.Start, span.End - 1)).LineNumber;
            for (int lineNumber = start; lineNumber <= end; lineNumber++)
            {
                TextLine line = text.Lines[lineNumber];
                int from = Math.Max(span.Start, line.Start);
                int to = Math.Min(span.End, line.End);
                if (to > from)
                {
                    runs.Add(new ClassifiedRun(lineNumber + 1, from - line.Start, to - from, primary, modifiers));
                }
            }
        }

        return runs;
    }

    private List<NavigableRun> Navigable(SemanticModel model, SyntaxNode root, SourceText text, CancellationToken ct, Func<int, LinePosition?>? map = null)
    {
        List<NavigableRun> runs = new();
        Dictionary<ISymbol, SymbolPlace?> places = new(SymbolEqualityComparer.Default);
        foreach (SyntaxToken token in root.DescendantTokens())
        {
            if (!token.IsKind(SyntaxKind.IdentifierToken) || token.Parent is not SimpleNameSyntax name)
            {
                continue;
            }

            LinePosition lineSpan;
            if (map is null)
            {
                lineSpan = text.Lines.GetLinePosition(token.SpanStart);
            }
            else if (map(token.SpanStart) is { } mapped)
            {
                lineSpan = mapped;
            }
            else
            {
                continue;
            }

            ISymbol? symbol = Target(model, name, ct);
            if (symbol is null or INamespaceSymbol || symbol.Kind == SymbolKind.ErrorType)
            {
                continue;
            }

            if (!places.TryGetValue(symbol, out SymbolPlace? place))
            {
                places[symbol] = place = DeclarationPlace(StandIn(symbol));
            }

            runs.Add(place is not null
                ? new NavigableRun(lineSpan.Line + 1, lineSpan.Character, token.Span.Length, NavigationTarget.Source, place, Display(symbol), "", KindOf(symbol))
                : new NavigableRun(lineSpan.Line + 1, lineSpan.Character, token.Span.Length, NavigationTarget.Metadata, null, Display(symbol), AssemblyOf(StandIn(symbol)), KindOf(symbol)));
        }

        return runs;
    }

    /// <summary>What a name refers to, for navigation: an implicit constructor goes to its type, a reduced extension to its definition.</summary>
    private static ISymbol? Target(SemanticModel model, ExpressionSyntax name, CancellationToken ct)
    {
        SymbolInfo info = model.GetSymbolInfo(name, ct);
        ISymbol? symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        return symbol is null ? null : Normalize(symbol);
    }

    private static ISymbol Normalize(ISymbol symbol)
    {
        symbol = symbol switch
        {
            IAliasSymbol alias => alias.Target,
            IMethodSymbol { ReducedFrom: { } reduced } => reduced,
            IMethodSymbol { MethodKind: MethodKind.Constructor, IsImplicitlyDeclared: true } ctor => ctor.ContainingType,
            _ => symbol,
        };
        return symbol.OriginalDefinition;
    }

    private List<OutlineEntry> Outline(SemanticModel model, SyntaxNode root, SourceText text, string path, CancellationToken ct, Func<int, LinePosition?>? map = null)
    {
        List<OutlineEntry> entries = new();
        IReadOnlySet<int> changed = change.ChangedLines(RepoPath.Normalize(path));
        void Visit(SyntaxNode node, int depth)
        {
            foreach (SyntaxNode child in node.ChildNodes())
            {
                switch (child)
                {
                    case BaseNamespaceDeclarationSyntax:
                        Visit(child, depth);
                        break;
                    case BaseTypeDeclarationSyntax or DelegateDeclarationSyntax:
                        Add(child, depth);
                        Visit(child, depth + 1);
                        break;
                    case BaseFieldDeclarationSyntax field:
                        foreach (VariableDeclaratorSyntax variable in field.Declaration.Variables)
                        {
                            Add(variable, depth, field);
                        }

                        break;
                    case MemberDeclarationSyntax and not GlobalStatementSyntax and not IncompleteMemberSyntax:
                        Add(child, depth);
                        break;
                }
            }
        }

        void Add(SyntaxNode node, int depth, SyntaxNode? whole = null)
        {
            ISymbol? symbol = model.GetDeclaredSymbol(node, ct);
            SyntaxToken? identifier = IdentifierOf(node);
            SyntaxToken anchor = identifier ?? node.GetFirstToken();
            TextSpan span = (whole ?? node).Span;
            LinePosition at;
            int startLine, endLine;
            if (map is null)
            {
                at = text.Lines.GetLinePosition(anchor.SpanStart);
                startLine = text.Lines.GetLineFromPosition(span.Start).LineNumber + 1;
                endLine = text.Lines.GetLineFromPosition(span.End).LineNumber + 1;
            }
            else if (map(anchor.SpanStart) is { } mapped)
            {
                // A view's @functions member: its lines are the view's, as far as its body maps.
                at = mapped;
                startLine = mapped.Line + 1;
                endLine = Math.Max(startLine, (map(Math.Max(span.Start, span.End - 1)) ?? mapped).Line + 1);
            }
            else
            {
                return;
            }

            string name = identifier?.ValueText ?? symbol?.Name ?? anchor.ValueText;
            bool isChanged = changed.Count > 0 && Enumerable.Range(startLine, endLine - startLine + 1).Any(changed.Contains);
            entries.Add(new OutlineEntry(name, symbol is null ? CodeSymbolKind.Unknown : KindOf(symbol), at.Line + 1, at.Character, anchor.Span.Length, endLine, depth, symbol is null ? name : symbol.ToDisplayString(NameFormat), isChanged));
        }

        Visit(root, 0);
        return entries;
    }

    private static SyntaxToken? IdentifierOf(SyntaxNode node) => node switch
    {
        BaseTypeDeclarationSyntax t => t.Identifier,
        DelegateDeclarationSyntax d => d.Identifier,
        MethodDeclarationSyntax m => m.Identifier,
        ConstructorDeclarationSyntax c => c.Identifier,
        DestructorDeclarationSyntax d => d.Identifier,
        PropertyDeclarationSyntax p => p.Identifier,
        EventDeclarationSyntax e => e.Identifier,
        EnumMemberDeclarationSyntax e => e.Identifier,
        VariableDeclaratorSyntax v => v.Identifier,
        IndexerDeclarationSyntax i => i.ThisKeyword,
        OperatorDeclarationSyntax o => o.OperatorToken,
        ConversionOperatorDeclarationSyntax c => c.Type.GetFirstToken(),
        _ => null,
    };

    private static List<FoldRun> Folds(SyntaxNode root, SourceText text)
    {
        List<FoldRun> folds = new();
        int Line(int position) => text.Lines.GetLineFromPosition(position).LineNumber + 1;
        void AddRange(int startLine, int endLine, CodeFoldKind kind, string label)
        {
            if (endLine > startLine)
            {
                folds.Add(new FoldRun(startLine, endLine, kind, label));
            }
        }

        foreach (SyntaxNode node in root.DescendantNodes(n => n is not (BlockSyntax or ExpressionSyntax)))
        {
            switch (node)
            {
                case NamespaceDeclarationSyntax ns:
                    AddRange(Line(ns.Name.SpanStart), Line(ns.CloseBraceToken.SpanStart), CodeFoldKind.Block, "{…}");
                    break;
                case BaseTypeDeclarationSyntax type when !type.OpenBraceToken.IsMissing && type.OpenBraceToken.Span.Length > 0:
                    AddRange(Line(type.Identifier.SpanStart), Line(type.CloseBraceToken.SpanStart), CodeFoldKind.Block, "{…}");
                    break;
                case BaseMethodDeclarationSyntax { Body: { } body } method:
                    AddRange(Line((IdentifierOf(method) ?? method.GetFirstToken()).SpanStart), Line(body.CloseBraceToken.SpanStart), CodeFoldKind.Block, "{…}");
                    break;
                case BaseMethodDeclarationSyntax { ExpressionBody: { } arrow } method:
                    AddRange(Line((IdentifierOf(method) ?? method.GetFirstToken()).SpanStart), Line(arrow.Span.End), CodeFoldKind.Block, "…");
                    break;
                case BasePropertyDeclarationSyntax { AccessorList: { } accessors } property:
                    AddRange(Line((IdentifierOf(property) ?? property.GetFirstToken()).SpanStart), Line(accessors.CloseBraceToken.SpanStart), CodeFoldKind.Block, "{…}");
                    break;
            }
        }

        // #region … #endregion.
        Stack<DirectiveTriviaSyntax> open = new();
        foreach (DirectiveTriviaSyntax directive in root.DescendantTrivia().Where(t => t.IsDirective).Select(t => t.GetStructure()).OfType<DirectiveTriviaSyntax>())
        {
            if (directive is RegionDirectiveTriviaSyntax)
            {
                open.Push(directive);
            }
            else if (directive is EndRegionDirectiveTriviaSyntax && open.Count > 0)
            {
                DirectiveTriviaSyntax region = open.Pop();
                string label = region.EndOfDirectiveToken.LeadingTrivia.ToString().Trim();
                AddRange(Line(region.SpanStart), Line(directive.SpanStart), CodeFoldKind.Region, label.Length > 0 ? label : "#region");
            }
        }

        // Doc comments and block comments over several lines.
        foreach (SyntaxTrivia trivia in root.DescendantTrivia())
        {
            if (trivia.IsKind(SyntaxKind.SingleLineDocumentationCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineDocumentationCommentTrivia))
            {
                TextSpan span = trivia.FullSpan;
                AddRange(Line(span.Start), Line(Math.Max(span.Start, span.End - 1)), CodeFoldKind.Comment, trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) ? "/* … */" : "/// …");
            }
        }

        // A run of using directives.
        foreach (SyntaxList<UsingDirectiveSyntax> usings in root.DescendantNodesAndSelf(n => n is CompilationUnitSyntax or BaseNamespaceDeclarationSyntax)
            .Select(n => n switch { CompilationUnitSyntax c => c.Usings, BaseNamespaceDeclarationSyntax b => b.Usings, _ => default })
            .Where(u => u.Count > 1))
        {
            AddRange(Line(usings[0].SpanStart), Line(usings[^1].Span.End), CodeFoldKind.Usings, "using …");
        }

        return [.. folds.OrderBy(f => f.StartLine).ThenByDescending(f => f.EndLine)];
    }

    // Symbol at a position

    /// <summary>The symbols at a position (several when overload resolution was ambiguous), or empty.</summary>
    public async Task<IReadOnlyList<ISymbol>> SymbolsAtAsync(string path, int line, int column, CancellationToken ct = default)
    {
        if (IsTypeScript(path))
        {
            return [];
        }

        if (IsWebFile(path))
        {
            return await RazorSymbolsAtAsync(path, line, column, ct).ConfigureAwait(false);
        }

        Document? document = _code.DocumentFor(path);
        if (document is null)
        {
            return [];
        }

        SourceText text = await document.GetTextAsync(ct).ConfigureAwait(false);
        if (line < 1 || line > text.Lines.Count)
        {
            return [];
        }

        TextLine textLine = text.Lines[line - 1];
        int position = textLine.Start + Math.Clamp(column, 0, textLine.End - textLine.Start);
        return await SymbolsAtAsync(document, position, textLine.Start, ct).ConfigureAwait(false);
    }

    /// <summary>The symbols at an offset of a document; <paramref name="lineStart"/> bounds the look back for a caret after a word.</summary>
    private async Task<IReadOnlyList<ISymbol>> SymbolsAtAsync(Document document, int position, int lineStart, CancellationToken ct)
    {
        SyntaxNode? root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        SemanticModel? model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);

        // A view's generated code that is too deep to read is replaced by something shorter, so a place in it may not exist.
        if (root is null || model is null || position > root.FullSpan.End)
        {
            return [];
        }

        SyntaxToken token = root.FindToken(position);

        // The caret just after a word still means that word.
        if (!IsNameToken(token) && position > lineStart)
        {
            SyntaxToken before = root.FindToken(position - 1);
            if (IsNameToken(before))
            {
                token = before;
            }
        }

        if (!IsNameToken(token) || token.Parent is not { } node)
        {
            return [];
        }

        if (node is SimpleNameSyntax or PredefinedTypeSyntax)
        {
            // In "new Foo(…)" Foo means the constructor when the repository declares one.
            if (node.Parent is ObjectCreationExpressionSyntax creation && creation.Type == node
                && model.GetSymbolInfo(creation, ct).Symbol is IMethodSymbol { IsImplicitlyDeclared: false } ctor && ctor.Locations.Any(l => l.IsInSource))
            {
                return [ctor.OriginalDefinition];
            }

            SymbolInfo info = model.GetSymbolInfo((ExpressionSyntax)node, ct);
            if (info.Symbol is { } symbol)
            {
                return [Normalize(symbol)];
            }

            if (info.CandidateSymbols.Length > 0)
            {
                return [.. info.CandidateSymbols.Select(Normalize).Distinct(SymbolEqualityComparer.Default)];
            }
        }

        ISymbol? declared = model.GetDeclaredSymbol(node, ct);
        if (declared is not null)
        {
            return [Normalize(declared)];
        }

        ISymbol found = await SymbolFinder.FindSymbolAtPositionAsync(model, token.SpanStart, _code.Workspace, ct).ConfigureAwait(false);
        return found is null or INamespaceSymbol ? [] : [Normalize(found)];
    }

    private static bool IsNameToken(SyntaxToken token) =>
        token.IsKind(SyntaxKind.IdentifierToken) || (token.Parent is PredefinedTypeSyntax) || token.IsKind(SyntaxKind.ThisKeyword) && token.Parent is IndexerDeclarationSyntax;

    public async Task<IReadOnlyList<DefinitionResult>> DefinitionAsync(string path, int line, int column, CancellationToken ct = default)
    {
        if (IsTypeScript(path))
        {
            return await TypeScriptDefinitionAsync(RepoPath.Normalize(path), line, column, ct).ConfigureAwait(false);
        }

        if (IsWebFile(path) && await WebDefinitionAsync(RepoPath.Normalize(path), line, column, ct).ConfigureAwait(false) is { } links)
        {
            return links;
        }

        IReadOnlyList<ISymbol> symbols = await SymbolsAtAsync(path, line, column, ct).ConfigureAwait(false);
        List<DefinitionResult> results = new();
        foreach (ISymbol found in symbols)
        {
            ISymbol symbol = StandIn(found);
            List<SymbolPlace> places = DeclarationPlaces(symbol);
            if (places.Count == 0)
            {
                results.Add(new DefinitionResult(MetadataPlace(symbol), true, AssemblyOf(symbol)));
                continue;
            }

            results.AddRange(places.Select(p => new DefinitionResult(p, false, "")));
        }

        return [.. results.DistinctBy(r => (r.Place.Path, r.Place.Line, r.Place.Column, r.Place.Name))];
    }

    public async Task<HoverResult?> HoverAsync(string path, int line, int column, CancellationToken ct = default)
    {
        if (IsTypeScript(path))
        {
            return await TypeScriptHoverAsync(RepoPath.Normalize(path), line, column, ct).ConfigureAwait(false);
        }

        if (IsWebFile(path) && await WebHoverAsync(RepoPath.Normalize(path), line, column, ct).ConfigureAwait(false) is { } web)
        {
            return web.Hover with { Link = web.Link };
        }

        IReadOnlyList<ISymbol> symbols = await SymbolsAtAsync(path, line, column, ct).ConfigureAwait(false);
        if (symbols.Count == 0)
        {
            return null;
        }

        ISymbol symbol = symbols[0];
        string signature = Signature(symbol);
        if (symbols.Count > 1)
        {
            signature += $" (+{symbols.Count - 1} other candidate{(symbols.Count > 2 ? "s" : "")})";
        }

        ISymbol standIn = StandIn(symbol);
        List<SymbolPlace> places = DeclarationPlaces(standIn);
        bool inView = IsProjectionClass(symbol.ContainingType);
        return new HoverResult(
            signature,
            KindOf(symbol),
            KindLabel(symbol),
            DocComments.For(symbol, ct),
            inView ? "" : symbol.ContainingType?.ToDisplayString(ContainerFormat) ?? "",
            inView ? "" : symbol.ContainingNamespace is { IsGlobalNamespace: false } ns ? ns.ToDisplayString() : "",
            places.Count == 0 ? AssemblyOf(standIn) : "",
            places.Count == 0,
            places)
        {
            SignatureParts = SignatureParts(symbol, signature),
        };
    }

    // Usages

    /// <summary>
    /// References, implementations, callers or bases of the symbol at a position. Results arrive through
    /// <paramref name="progress"/> as they are found and are also returned; cancelling stops the search.
    /// Null when there is no symbol at the position.
    /// </summary>
    public async Task<(ISymbol Symbol, IReadOnlyList<Usage> Usages)?> FindUsagesAsync(
        string path, int line, int column, UsageSearch search, IProgress<UsageProgress>? progress, CancellationToken ct = default)
    {
        (UsageSubject Subject, IReadOnlyList<Usage> Usages)? found = await SearchUsagesAsync(path, line, column, search, progress, ct).ConfigureAwait(false);
        return found is { Subject.Symbol: { } symbol } ? (symbol, found.Value.Usages) : null;
    }

    public async Task<IReadOnlyList<Usage>> ReferencesAsync(ISymbol symbol, IProgress<UsageProgress>? progress, CancellationToken ct)
    {
        ReferenceListener listener = new(this, progress);
        IEnumerable<ReferencedSymbol> found = await SymbolFinder.FindReferencesAsync(symbol, _code.Solution, listener, documents: null, ct).ConfigureAwait(false);
        List<Usage> usages = new();
        foreach (SymbolPlace definition in DeclarationPlaces(symbol))
        {
            usages.Add(new Usage(definition, UsageKind.Definition, definition.Container));
        }

        foreach (ReferenceLocation reference in found.SelectMany(r => r.Locations))
        {
            if (await UsageAtAsync(reference.Location, symbol, UsageKind.Reference, ct).ConfigureAwait(false) is { } usage)
            {
                usages.Add(usage);
            }
        }

        // Forms, links and AJAX calls to a handler; elements using a tag helper; views rendering a partial…
        List<Usage> markup = await MarkupUsagesAsync(symbol, ct).ConfigureAwait(false);
        progress?.Report(new UsageProgress(markup, 0, 0));
        usages.AddRange(markup);
        List<Usage> distinct = Distinct(usages);
        listener.Finish();
        return distinct;
    }

    private async Task<IReadOnlyList<Usage>> ImplementationsAsync(ISymbol symbol, IProgress<UsageProgress>? progress, CancellationToken ct)
    {
        Solution solution = _code.Solution;
        List<(ISymbol Symbol, UsageKind Kind)> results = new();
        switch (symbol)
        {
            case INamedTypeSymbol { TypeKind: TypeKind.Interface } type:
                results.AddRange((await SymbolFinder.FindImplementationsAsync(type, solution, cancellationToken: ct).ConfigureAwait(false)).Select(s => ((ISymbol)s, UsageKind.Implementation)));
                results.AddRange((await SymbolFinder.FindDerivedInterfacesAsync(type, solution, cancellationToken: ct).ConfigureAwait(false)).Select(s => ((ISymbol)s, UsageKind.Derived)));
                break;
            case INamedTypeSymbol type:
                results.AddRange((await SymbolFinder.FindDerivedClassesAsync(type, solution, cancellationToken: ct).ConfigureAwait(false)).Select(s => ((ISymbol)s, UsageKind.Derived)));
                break;
            case { ContainingType.TypeKind: TypeKind.Interface }:
                results.AddRange((await SymbolFinder.FindImplementationsAsync(symbol, solution, cancellationToken: ct).ConfigureAwait(false)).Select(s => (s, UsageKind.Implementation)));
                break;
            case { IsAbstract: true } or { IsVirtual: true } or { IsOverride: true }:
                results.AddRange((await SymbolFinder.FindOverridesAsync(symbol, solution, cancellationToken: ct).ConfigureAwait(false)).Select(s => (s, UsageKind.Override)));
                break;
        }

        // A concrete member with nothing below it goes to itself, as Visual Studio's Go To Implementation does.
        if (results.Count == 0 && symbol is not INamedTypeSymbol { TypeKind: TypeKind.Interface } && !symbol.IsAbstract)
        {
            results.Add((symbol, UsageKind.Definition));
        }

        List<Usage> usages = Distinct([.. results.SelectMany(r => UsagesOf(r.Symbol, r.Kind))]);
        progress?.Report(new UsageProgress(usages, 1, 1));
        return usages;
    }

    private List<Usage> Bases(ISymbol symbol, IProgress<UsageProgress>? progress)
    {
        List<ISymbol> bases = new();
        switch (symbol)
        {
            case INamedTypeSymbol type:
                for (INamedTypeSymbol? b = type.BaseType; b is not null && b.SpecialType != SpecialType.System_Object; b = b.BaseType)
                {
                    bases.Add(b.OriginalDefinition);
                }

                bases.AddRange(type.AllInterfaces.Select(i => i.OriginalDefinition));
                break;
            default:
                for (ISymbol? o = Overridden(symbol); o is not null; o = Overridden(o))
                {
                    bases.Add(o.OriginalDefinition);
                }

                if (symbol.ContainingType is { } container)
                {
                    foreach (ISymbol member in container.AllInterfaces.SelectMany(i => i.GetMembers(symbol.Name)))
                    {
                        if (container.FindImplementationForInterfaceMember(member) is { } implementation && SymbolEqualityComparer.Default.Equals(implementation.OriginalDefinition, symbol.OriginalDefinition))
                        {
                            bases.Add(member.OriginalDefinition);
                        }
                    }
                }

                break;
        }

        List<Usage> usages = Distinct([.. bases.Distinct(SymbolEqualityComparer.Default).SelectMany(b => UsagesOf(b, UsageKind.Base))]);
        progress?.Report(new UsageProgress(usages, 1, 1));
        return usages;
    }

    private static ISymbol? Overridden(ISymbol symbol) => symbol switch
    {
        IMethodSymbol m => m.OverriddenMethod,
        IPropertySymbol p => p.OverriddenProperty,
        IEventSymbol e => e.OverriddenEvent,
        _ => null,
    };

    private async Task<IReadOnlyList<Usage>> CallersAsync(ISymbol symbol, IProgress<UsageProgress>? progress, CancellationToken ct)
    {
        IEnumerable<SymbolCallerInfo> callers = await SymbolFinder.FindCallersAsync(symbol, _code.Solution, ct).ConfigureAwait(false);
        List<Usage> usages = new();
        foreach (SymbolCallerInfo caller in callers)
        {
            foreach (Location location in caller.Locations)
            {
                if (Place(location, caller.CallingSymbol) is { } place)
                {
                    usages.Add(new Usage(place, UsageKind.Call, Display(caller.CallingSymbol)));
                }
            }
        }

        List<Usage> distinct = Distinct(usages);
        progress?.Report(new UsageProgress(distinct, 1, 1));
        return distinct;
    }

    /// <summary>A symbol's declarations as usages, or one metadata entry when it has none in source.</summary>
    private List<Usage> UsagesOf(ISymbol symbol, UsageKind kind)
    {
        List<SymbolPlace> places = DeclarationPlaces(symbol);
        return places.Count == 0
            ? [new Usage(MetadataPlace(symbol), kind, Container(symbol), true, AssemblyOf(symbol))]
            : [.. places.Select(p => new Usage(p, kind, Container(symbol)))];
    }

    private async Task<Usage?> UsageAtAsync(Location location, ISymbol symbol, UsageKind kind, CancellationToken ct)
    {
        if (location.SourceTree is { } generated && Web.RazorProjection.IsGeneratedPath(generated.FilePath))
        {
            // In a view's C#: the view is what encloses it; @model and @inject say how the view uses the type.
            return MappedPlace(generated, location.SourceSpan, symbol) is { } mapped
                ? new Usage(mapped.Place, RazorUsageKind(mapped.Role, kind), System.IO.Path.GetFileName(mapped.Place.Path) + mapped.Role switch
                {
                    Web.ProjectionRole.Model => " (@model)",
                    Web.ProjectionRole.Inject => " (@inject)",
                    Web.ProjectionRole.Inherits => " (@inherits)",
                    _ => "",
                })
                : null;
        }

        if (Place(location, symbol) is not { } place)
        {
            return null;
        }

        string enclosing = "";
        if (location.SourceTree is { } tree && _code.Solution.GetDocument(tree) is { } document
            && await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is { } model
            && model.GetEnclosingSymbol(location.SourceSpan.Start, ct) is { } around)
        {
            ISymbol member = around;
            while (member is IMethodSymbol { MethodKind: MethodKind.AnonymousFunction or MethodKind.LocalFunction } && member.ContainingSymbol is { } outer)
            {
                member = outer;
            }

            if (member is INamespaceSymbol)
            {
                // In a base list or an attribute: the type being declared.
                SyntaxNode node = (await tree.GetRootAsync(ct).ConfigureAwait(false)).FindNode(location.SourceSpan);
                member = node.AncestorsAndSelf().OfType<BaseTypeDeclarationSyntax>().Select(t => model.GetDeclaredSymbol(t, ct)).FirstOrDefault() ?? member;
            }

            enclosing = member switch
            {
                INamespaceSymbol => "",
                IMethodSymbol { Name: WellKnownMemberNames.TopLevelStatementsEntryPointMethodName } => "top-level statements",
                _ => Display(member, withContainer: true),
            };
        }

        return new Usage(place, kind, enclosing);
    }

    private static List<Usage> Distinct(IEnumerable<Usage> usages) =>
        [.. usages.DistinctBy(u => (u.Place.Path, u.Place.Line, u.Place.Column, u.Kind == UsageKind.Definition, u.InMetadata ? u.Place.Name : ""))
            .OrderBy(u => u.Kind == UsageKind.Definition ? 0 : 1)
            .ThenBy(u => u.Place.Path, StringComparer.Ordinal)
            .ThenBy(u => u.Place.Line)
            .ThenBy(u => u.Place.Column)];

    /// <summary>Streams references to a progress listener as Roslyn finds them, batched per document.</summary>
    private sealed class ReferenceListener(SymbolQueries queries, IProgress<UsageProgress>? progress) : IFindReferencesProgress
    {
        private readonly Lock _gate = new();
        private readonly List<Usage> _pending = [];
        private readonly HashSet<(string, int, int)> _seen = [];
        private int _searched;
        private int _total;

        public void OnStarted()
        {
        }

        public void OnCompleted()
        {
        }

        public void OnDefinitionFound(ISymbol symbol)
        {
        }

        public void OnFindInDocumentStarted(Document document)
        {
        }

        public void OnFindInDocumentCompleted(Document document) => Flush();

        public void OnReferenceFound(ISymbol symbol, ReferenceLocation location)
        {
            if (progress is null || queries.Place(location.Location, symbol) is not { } place)
            {
                return;
            }

            lock (_gate)
            {
                if (_seen.Add((place.Path, place.Line, place.Column)))
                {
                    _pending.Add(new Usage(place, UsageKind.Reference, ""));
                }
            }
        }

        /// <summary>Roslyn counts its work items (documents, mostly) as it goes.</summary>
        public void ReportProgress(int current, int maximum)
        {
            lock (_gate)
            {
                _searched = Math.Max(_searched, current);
                _total = Math.Max(_total, maximum);
            }

            Flush();
        }

        private void Flush(bool final = false)
        {
            if (progress is null)
            {
                return;
            }

            UsageProgress report;
            lock (_gate)
            {
                if (final)
                {
                    _searched = _total = Math.Max(Math.Max(_total, _searched), 1);
                }

                report = new UsageProgress([.. _pending], _searched, Math.Max(_total, _searched));
                _pending.Clear();
            }

            progress.Report(report);
        }

        /// <summary>The last report: everything searched. The final list replaces what was streamed (definitions, enclosing members).</summary>
        public void Finish() => Flush(final: true);
    }

    // Search and lenses

    /// <summary>Types and members whose name matches (camel humps allowed: "GIFP" finds GetInvoicesForPeriod), best first.</summary>
    public async Task<IReadOnlyList<SymbolPlace>> SearchAsync(string query, int limit, CancellationToken ct = default)
    {
        query = query.Trim();
        if (query.Length == 0)
        {
            return [];
        }

        IEnumerable<ISymbol> found = await SymbolFinder.FindSourceDeclarationsWithPatternAsync(_code.Solution, query, SymbolFilter.TypeAndMember, ct).ConfigureAwait(false);
        return [.. found
            .Where(s => !s.IsImplicitlyDeclared && s is not IMethodSymbol { MethodKind: MethodKind.PropertyGet or MethodKind.PropertySet or MethodKind.EventAdd or MethodKind.EventRemove })
            .Select(s => (Symbol: s, Rank: Rank(s.Name, query)))
            .OrderBy(x => x.Rank)
            .ThenBy(x => x.Symbol.Name.Length)
            .ThenBy(x => x.Symbol.Name, StringComparer.Ordinal)
            .Select(x => DeclarationPlace(x.Symbol))
            .OfType<SymbolPlace>()
            .DistinctBy(p => (p.Path, p.Line, p.Column))
            .Take(Math.Clamp(limit <= 0 ? 100 : limit, 1, 500))];
    }

    private static int Rank(string name, string query) =>
        name.Equals(query, StringComparison.Ordinal) ? 0
        : name.Equals(query, StringComparison.OrdinalIgnoreCase) ? 1
        : name.StartsWith(query, StringComparison.OrdinalIgnoreCase) ? 2
        : name.Contains(query, StringComparison.OrdinalIgnoreCase) ? 3
        : 4;

    /// <summary>For each changed type or member of a file: its references, and how many are in files outside the change.</summary>
    public async Task<IReadOnlyList<MemberLens>> LensesAsync(string path, CancellationToken ct = default)
    {
        Document? document = _code.DocumentFor(path);
        if (document is null)
        {
            return [];
        }

        SemanticModel? model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
        SyntaxNode? root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
        SourceText text = await document.GetTextAsync(ct).ConfigureAwait(false);
        if (model is null || root is null)
        {
            return [];
        }

        List<OutlineEntry> changedEntries = Outline(model, root, text, path, ct).Where(e => e.Changed).ToList();
        MemberLens?[] lenses = new MemberLens?[changedEntries.Count];
        await Parallel.ForEachAsync(
            Enumerable.Range(0, changedEntries.Count),
            new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = 4 },
            async (i, token) =>
            {
                OutlineEntry entry = changedEntries[i];
                IReadOnlyList<ISymbol> symbols = await SymbolsAtAsync(path, entry.Line, entry.Column, token).ConfigureAwait(false);
                if (symbols.Count == 0)
                {
                    return;
                }

                (int references, int outside) = await CountReferencesAsync(symbols[0], token).ConfigureAwait(false);
                lenses[i] = new MemberLens(entry.Name, entry.Kind, entry.Line, entry.Column, entry.Length, entry.Detail, references, outside);
            }).ConfigureAwait(false);
        return [.. lenses.OfType<MemberLens>()];
    }

    // Places

    /// <summary>Where a symbol is declared in the repository, every part of it (partial types, partial methods).</summary>
    public List<SymbolPlace> DeclarationPlaces(ISymbol symbol)
    {
        List<ISymbol> symbols = new() { symbol };
        if (symbol is IMethodSymbol { PartialImplementationPart: { } implementation })
        {
            symbols.Add(implementation);
        }

        return [.. symbols.SelectMany(s => s.Locations).Where(l => l.IsInSource && !IsGeneratedTree(l.SourceTree)).Select(l => Place(l, symbol)).OfType<SymbolPlace>()
            .DistinctBy(p => (p.Path, p.Line, p.Column))];
    }

    private SymbolPlace? DeclarationPlace(ISymbol symbol) => DeclarationPlaces(symbol).FirstOrDefault();

    internal SymbolPlace? Place(Location location, ISymbol symbol)
    {
        if (!location.IsInSource || location.SourceTree is not { } tree)
        {
            return null;
        }

        if (Web.RazorProjection.IsGeneratedPath(tree.FilePath))
        {
            return MappedPlace(tree, location.SourceSpan, symbol)?.Place;
        }

        if (IsGeneratedTree(tree))
        {
            return null;
        }

        string path = RepoPath.Normalize(tree.FilePath);
        SourceText text = tree.GetText();
        LinePosition position = text.Lines.GetLinePosition(location.SourceSpan.Start);
        TextLine line = text.Lines[position.Line];
        string lineText = text.ToString(line.Span);
        int length = Math.Min(location.SourceSpan.Length, line.End - location.SourceSpan.Start);
        return new SymbolPlace(
            path,
            position.Line + 1,
            position.Character,
            Math.Max(0, length),
            lineText.Length > MaxLineText ? lineText[..MaxLineText] : lineText,
            Display(symbol),
            KindOf(symbol),
            Container(symbol),
            change.InChange(path),
            change.IsChangedLine(path, position.Line + 1));
    }

    private static SymbolPlace MetadataPlace(ISymbol symbol) =>
        new("", 0, 0, 0, "", Display(symbol), KindOf(symbol), Container(symbol), false, false);

    private static bool IsGeneratedTree(SyntaxTree? tree) =>
        tree?.FilePath is { } path && path.EndsWith(".GlobalUsings.g.cs", StringComparison.OrdinalIgnoreCase);

    /// <summary>The quick info signature: types with their namespace, members with their containing type.</summary>
    public static string Signature(ISymbol symbol) => symbol is INamedTypeSymbol or INamespaceSymbol
        ? symbol.ToDisplayString(TypeSignatureFormat)
        : IsProjectionClass(symbol.ContainingType)
            ? symbol.ToDisplayString(SignatureFormat).Replace(symbol.ContainingType!.ToDisplayString(SignatureFormat) + ".", "", StringComparison.Ordinal)
            : symbol.ToDisplayString(SignatureFormat);

    /// <summary>
    /// <paramref name="signature"/> (from <see cref="Signature(ISymbol)"/>, perhaps with words appended) as classified runs
    /// from Roslyn's display parts, so the app colours it like the code. Empty when the parts don't spell it.
    /// </summary>
    public static IReadOnlyList<SignaturePiece> SignatureParts(ISymbol symbol, string signature)
    {
        SymbolDisplayFormat format = symbol is INamedTypeSymbol or INamespaceSymbol
            ? TypeSignatureFormat
            : IsProjectionClass(symbol.ContainingType) ? SignatureFormat.RemoveMemberOptions(SymbolDisplayMemberOptions.IncludeContainingType) : SignatureFormat;
        List<SignaturePiece> pieces = new();
        foreach (SymbolDisplayPart part in symbol.ToDisplayParts(format))
        {
            string text = part.ToString();
            if (text.Length > 0)
            {
                pieces.Add(new SignaturePiece(text, ClassificationOf(part)));
            }
        }

        string spelled = string.Concat(pieces.Select(p => p.Text));
        if (!signature.StartsWith(spelled, StringComparison.Ordinal) || spelled.Length == 0)
        {
            return [];
        }

        if (signature.Length > spelled.Length)
        {
            pieces.Add(new SignaturePiece(signature[spelled.Length..], ""));
        }

        return pieces;
    }

    /// <summary>The Roslyn classification name for a display part (what <c>ClassifiedSpan.classification</c> carries).</summary>
    private static string ClassificationOf(SymbolDisplayPart part) => part.Kind switch
    {
        SymbolDisplayPartKind.Keyword => ClassificationTypeNames.Keyword,
        SymbolDisplayPartKind.ClassName => part.Symbol is INamedTypeSymbol { IsRecord: true } ? ClassificationTypeNames.RecordClassName : ClassificationTypeNames.ClassName,
        SymbolDisplayPartKind.RecordClassName => ClassificationTypeNames.RecordClassName,
        SymbolDisplayPartKind.StructName => part.Symbol is INamedTypeSymbol { IsRecord: true } ? ClassificationTypeNames.RecordStructName : ClassificationTypeNames.StructName,
        SymbolDisplayPartKind.RecordStructName => ClassificationTypeNames.RecordStructName,
        SymbolDisplayPartKind.InterfaceName => ClassificationTypeNames.InterfaceName,
        SymbolDisplayPartKind.EnumName => ClassificationTypeNames.EnumName,
        SymbolDisplayPartKind.DelegateName => ClassificationTypeNames.DelegateName,
        SymbolDisplayPartKind.TypeParameterName => ClassificationTypeNames.TypeParameterName,
        SymbolDisplayPartKind.NamespaceName => ClassificationTypeNames.NamespaceName,
        SymbolDisplayPartKind.MethodName => part.Symbol is IMethodSymbol { IsExtensionMethod: true } ? ClassificationTypeNames.ExtensionMethodName : ClassificationTypeNames.MethodName,
        SymbolDisplayPartKind.ExtensionMethodName => ClassificationTypeNames.ExtensionMethodName,
        SymbolDisplayPartKind.PropertyName => ClassificationTypeNames.PropertyName,
        SymbolDisplayPartKind.FieldName => ClassificationTypeNames.FieldName,
        SymbolDisplayPartKind.ConstantName => ClassificationTypeNames.ConstantName,
        SymbolDisplayPartKind.EnumMemberName => ClassificationTypeNames.EnumMemberName,
        SymbolDisplayPartKind.EventName => ClassificationTypeNames.EventName,
        SymbolDisplayPartKind.LocalName => ClassificationTypeNames.LocalName,
        SymbolDisplayPartKind.ParameterName => ClassificationTypeNames.ParameterName,
        SymbolDisplayPartKind.LabelName => ClassificationTypeNames.LabelName,
        SymbolDisplayPartKind.NumericLiteral => ClassificationTypeNames.NumericLiteral,
        SymbolDisplayPartKind.StringLiteral => ClassificationTypeNames.StringLiteral,
        SymbolDisplayPartKind.Operator => ClassificationTypeNames.Operator,
        SymbolDisplayPartKind.Punctuation => ClassificationTypeNames.Punctuation,
        SymbolDisplayPartKind.ErrorTypeName => ClassificationTypeNames.Identifier,
        SymbolDisplayPartKind.AliasName or SymbolDisplayPartKind.AssemblyName or SymbolDisplayPartKind.ModuleName => ClassificationTypeNames.Identifier,
        _ => "",
    };

    /// <summary>The class a view's projection declares (never shown).</summary>
    private static bool IsProjectionClass(INamedTypeSymbol? type) => type is not null && type.Name.StartsWith("__LumenView_", StringComparison.Ordinal);

    /// <summary>
    /// A member only a view's projection declares (<c>Model</c>, <c>Html</c>, <c>ViewData</c>): navigation goes to its
    /// type, the place the reader means. Anything else is itself.
    /// </summary>
    private ISymbol StandIn(ISymbol symbol)
    {
        if (!IsProjectionClass(symbol.ContainingType) || DeclarationPlaces(symbol).Count > 0)
        {
            return symbol;
        }

        ITypeSymbol? type = symbol switch
        {
            IPropertySymbol property => property.Type,
            IFieldSymbol field => field.Type,
            _ => null,
        };
        return type is INamedTypeSymbol named ? named.OriginalDefinition : symbol;
    }

    public static string Display(ISymbol symbol, bool withContainer = false)
    {
        if (symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol)
        {
            return symbol.Name;
        }

        string name = symbol.ToDisplayString(NameFormat);
        return withContainer && symbol.ContainingType is { } type ? type.ToDisplayString(NameFormat) + "." + name : name;
    }

    public static string Container(ISymbol symbol) =>
        symbol switch
        {
            ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol => symbol.ContainingSymbol is { } owner ? Display(owner, withContainer: true) : "",
            _ when symbol.ContainingType is { } type => type.ToDisplayString(ContainerFormat),
            _ when symbol.ContainingNamespace is { IsGlobalNamespace: false } ns => ns.ToDisplayString(),
            _ => "",
        };

    public static string AssemblyOf(ISymbol symbol) =>
        symbol.ContainingAssembly is { } assembly ? $"{assembly.Identity.Name} {assembly.Identity.Version}" : "";

    public static CodeSymbolKind KindOf(ISymbol symbol) => symbol switch
    {
        INamespaceSymbol => CodeSymbolKind.Namespace,
        INamedTypeSymbol { TypeKind: TypeKind.Interface } => CodeSymbolKind.Interface,
        INamedTypeSymbol { TypeKind: TypeKind.Enum } => CodeSymbolKind.Enum,
        INamedTypeSymbol { TypeKind: TypeKind.Delegate } => CodeSymbolKind.Delegate,
        INamedTypeSymbol { IsRecord: true, TypeKind: TypeKind.Struct } => CodeSymbolKind.RecordStruct,
        INamedTypeSymbol { IsRecord: true } => CodeSymbolKind.Record,
        INamedTypeSymbol { TypeKind: TypeKind.Struct } => CodeSymbolKind.Struct,
        INamedTypeSymbol => CodeSymbolKind.Class,
        IMethodSymbol { MethodKind: MethodKind.Constructor or MethodKind.StaticConstructor } => CodeSymbolKind.Constructor,
        IMethodSymbol { MethodKind: MethodKind.Destructor } => CodeSymbolKind.Destructor,
        IMethodSymbol { MethodKind: MethodKind.UserDefinedOperator or MethodKind.Conversion or MethodKind.BuiltinOperator } => CodeSymbolKind.Operator,
        IMethodSymbol { MethodKind: MethodKind.LocalFunction } => CodeSymbolKind.LocalFunction,
        IMethodSymbol => CodeSymbolKind.Method,
        IPropertySymbol { IsIndexer: true } => CodeSymbolKind.Indexer,
        IPropertySymbol => CodeSymbolKind.Property,
        IFieldSymbol { ContainingType.TypeKind: TypeKind.Enum } => CodeSymbolKind.EnumMember,
        IFieldSymbol { IsConst: true } => CodeSymbolKind.Constant,
        IFieldSymbol => CodeSymbolKind.Field,
        IEventSymbol => CodeSymbolKind.Event,
        ILocalSymbol => CodeSymbolKind.Local,
        IParameterSymbol => CodeSymbolKind.Parameter,
        ITypeParameterSymbol => CodeSymbolKind.TypeParameter,
        ILabelSymbol => CodeSymbolKind.Label,
        IRangeVariableSymbol => CodeSymbolKind.RangeVariable,
        _ => CodeSymbolKind.Unknown,
    };

    /// <summary>Visual Studio's quick info prefix: "class", "local variable", "extension method"…</summary>
    public static string KindLabel(ISymbol symbol) => symbol switch
    {
        IMethodSymbol { IsExtensionMethod: true } => "extension method",
        IMethodSymbol { MethodKind: MethodKind.LocalFunction } => "local function",
        ILocalSymbol { IsConst: true } => "local constant",
        ILocalSymbol => "local variable",
        IParameterSymbol => "parameter",
        IRangeVariableSymbol => "range variable",
        ITypeParameterSymbol => "type parameter",
        IFieldSymbol { IsConst: true, ContainingType.TypeKind: not TypeKind.Enum } => "constant",
        _ => KindOf(symbol) switch
        {
            CodeSymbolKind.RecordStruct => "record struct",
            CodeSymbolKind.EnumMember => "enum member",
            var kind => kind.ToString().ToLowerInvariant(),
        },
    };
}
