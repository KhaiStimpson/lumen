using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Roslyn.Symbols;

/// <summary>Identifiers by where they resolve: repository source, framework or package metadata, or nowhere.</summary>
public sealed record ResolutionCounts(int Identifiers, int ToSource, int ToMetadata, int Unresolved)
{
    public static readonly ResolutionCounts Zero = new(0, 0, 0, 0);

    public double SourceShare => Identifiers == 0 ? 0 : (double)ToSource / Identifiers;

    public double MetadataShare => Identifiers == 0 ? 0 : (double)ToMetadata / Identifiers;

    public double UnresolvedShare => Identifiers == 0 ? 0 : (double)Unresolved / Identifiers;

    public double ResolvedShare => Identifiers == 0 ? 0 : (double)(ToSource + ToMetadata) / Identifiers;

    public ResolutionCounts Plus(ResolutionCounts other) => new(Identifiers + other.Identifiers, ToSource + other.ToSource, ToMetadata + other.ToMetadata, Unresolved + other.Unresolved);
}

/// <summary>Markup link figures for a side, and the identifiers in views' C# by where they resolved.</summary>
public sealed record MarkupResolution(Web.WebStats Links, ResolutionCounts RazorIdentifiers, int ViewsBound, TimeSpan SurveyTime);

/// <summary>How one project's identifiers resolved, and how long binding its files took.</summary>
public sealed record ProjectResolution(
    WorkspaceProject Project,
    int FilesBound,
    ResolutionCounts All,
    ResolutionCounts RepositoryNamed,
    TimeSpan BindTime);

/// <summary>
/// Symbol resolution figures for a workspace (docs/code-area.md, part 2: "resolution rates are added to the anonymized
/// slicing report"). Every identifier in every file is bound; "repository-named" are those whose name matches a type
/// or member the repository declares, the figure the feasibility test measured. Stops at a time budget and says so.
/// <see cref="TopUnresolved"/> names things: it is for local diagnosis only and never goes into a report.
/// </summary>
public sealed record ResolutionSurvey(
    IReadOnlyList<ProjectResolution> Projects,
    IReadOnlyList<SkippedProject> Skipped,
    WorkspaceStats Stats,
    bool Sampled,
    TimeSpan Total,
    IReadOnlyList<double> FileBindMilliseconds,
    IReadOnlyDictionary<string, int> TopUnresolved)
{
    /// <summary>Markup links and views' C# (docs/code-area.md, part 5); null when the web side isn't built.</summary>
    public MarkupResolution? Markup { get; init; }

    public ResolutionCounts All => Projects.Aggregate(ResolutionCounts.Zero, (sum, p) => sum.Plus(p.All));

    public ResolutionCounts RepositoryNamed => Projects.Aggregate(ResolutionCounts.Zero, (sum, p) => sum.Plus(p.RepositoryNamed));

    public static async Task<ResolutionSurvey> RunAsync(CodeWorkspace workspace, TimeSpan budget, CancellationToken cancellationToken = default)
    {
        var total = Stopwatch.StartNew();
        var solution = workspace.Solution;
        var declared = await DeclaredNamesAsync(solution, cancellationToken).ConfigureAwait(false);
        var results = new List<ProjectResolution>();
        var times = new ConcurrentBag<double>();
        var lost = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var sampled = false;
        foreach (var project in workspace.Projects)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (solution.GetProject(project.Id) is not { } roslyn)
            {
                continue;
            }

            var watch = Stopwatch.StartNew();
            var all = new int[4];
            var named = new int[4];
            var bound = 0;
            var documents = roslyn.Documents.Where(d => !IsGenerated(d)).ToList();
            await Parallel.ForEachAsync(
                documents,
                new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) },
                async (document, ct) =>
                {
                    if (total.Elapsed > budget)
                    {
                        sampled = true;
                        return;
                    }

                    var one = Stopwatch.StartNew();
                    var model = await document.GetSemanticModelAsync(ct).ConfigureAwait(false);
                    var root = await document.GetSyntaxRootAsync(ct).ConfigureAwait(false);
                    if (model is null || root is null)
                    {
                        return;
                    }

                    var local = new int[4];
                    var localNamed = new int[4];
                    foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
                    {
                        if (name.Parent is NameEqualsSyntax or NameColonSyntax)
                        {
                            continue;
                        }

                        var where = Classify(model, name, ct);
                        local[0]++;
                        local[where]++;
                        if (declared.Contains(name.Identifier.ValueText))
                        {
                            localNamed[0]++;
                            localNamed[where]++;
                            if (where == 3)
                            {
                                lost.AddOrUpdate(name.Identifier.ValueText, 1, (_, n) => n + 1);
                            }
                        }
                    }

                    times.Add(one.Elapsed.TotalMilliseconds);
                    lock (all)
                    {
                        bound++;
                        for (var i = 0; i < 4; i++)
                        {
                            all[i] += local[i];
                            named[i] += localNamed[i];
                        }
                    }
                }).ConfigureAwait(false);

            results.Add(new ProjectResolution(project, bound, Counts(all), Counts(named), watch.Elapsed));
        }

        var sorted = times.Order().ToList();
        var top = lost.OrderByDescending(kv => kv.Value).Take(25).ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        var markup = await MarkupAsync(workspace, cancellationToken).ConfigureAwait(false);
        return new ResolutionSurvey(results, workspace.Skipped, workspace.Stats, sampled, total.Elapsed, sorted, top) { Markup = markup };
    }

    /// <summary>
    /// Markup link figures and how the identifiers in views' C# resolved (only what the projection copied from a view
    /// counts, so the projection's own <c>Model</c> or <c>Html</c> declarations never do).
    /// </summary>
    private static async Task<MarkupResolution?> MarkupAsync(CodeWorkspace workspace, CancellationToken ct)
    {
        var watch = Stopwatch.StartNew();
        var stats = await workspace.WebReadyAsync(ct).ConfigureAwait(false);
        if (workspace.WebIfReady() is not { } web)
        {
            return null;
        }

        var counts = new int[4];
        var views = 0;
        foreach (var projection in web.Projections)
        {
            if (workspace.GeneratedDocument(projection.GeneratedPath) is not { } document
                || await document.GetSemanticModelAsync(ct).ConfigureAwait(false) is not { } model
                || await document.GetSyntaxRootAsync(ct).ConfigureAwait(false) is not { } root)
            {
                continue;
            }

            views++;
            foreach (var name in root.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                if (name.Parent is NameEqualsSyntax or NameColonSyntax || projection.ToOriginal(name.SpanStart) is not { } original || original.Path != projection.ViewPath)
                {
                    continue;
                }

                var where = Classify(model, name, ct);
                counts[0]++;
                counts[where]++;
            }
        }

        return new MarkupResolution(stats, Counts(counts), views, watch.Elapsed);
    }

    private static ResolutionCounts Counts(int[] counts) => new(counts[0], counts[1], counts[2], counts[3]);

    /// <summary>1 source, 2 metadata, 3 unresolved.</summary>
    private static int Classify(SemanticModel model, SimpleNameSyntax name, CancellationToken ct)
    {
        var info = model.GetSymbolInfo(name, ct);
        var symbol = info.Symbol ?? info.CandidateSymbols.FirstOrDefault();
        if (symbol is null || symbol.Kind == SymbolKind.ErrorType)
        {
            return 3;
        }

        if (symbol is ILocalSymbol or IParameterSymbol or IRangeVariableSymbol or ILabelSymbol)
        {
            return 1;
        }

        return symbol.Locations.Any(l => l.IsInSource) ? 1 : 2;
    }

    /// <summary>The SDK's generated global usings and the views' C# projections: never the repository's own code.</summary>
    internal static bool IsGenerated(Document document) =>
        document.FilePath is { } path && path.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase)
            && (path.Contains("/obj/", StringComparison.OrdinalIgnoreCase) || path.StartsWith("obj/", StringComparison.OrdinalIgnoreCase));

    /// <summary>Names of every type and member the repository declares.</summary>
    private static async Task<HashSet<string>> DeclaredNamesAsync(Solution solution, CancellationToken ct)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var document in solution.Projects.SelectMany(p => p.Documents).Where(d => !IsGenerated(d)))
        {
            if (await document.GetSyntaxRootAsync(ct).ConfigureAwait(false) is not { } root)
            {
                continue;
            }

            foreach (var node in root.DescendantNodes(n => n is not (BlockSyntax or ArrowExpressionClauseSyntax)))
            {
                switch (node)
                {
                    case BaseTypeDeclarationSyntax t:
                        names.Add(t.Identifier.ValueText);
                        break;
                    case MethodDeclarationSyntax m:
                        names.Add(m.Identifier.ValueText);
                        break;
                    case PropertyDeclarationSyntax p:
                        names.Add(p.Identifier.ValueText);
                        break;
                    case DelegateDeclarationSyntax d:
                        names.Add(d.Identifier.ValueText);
                        break;
                    case EnumMemberDeclarationSyntax e:
                        names.Add(e.Identifier.ValueText);
                        break;
                }
            }
        }

        return names;
    }
}
