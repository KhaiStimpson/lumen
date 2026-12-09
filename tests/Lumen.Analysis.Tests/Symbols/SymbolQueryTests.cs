using Lumen.Analysis.Tests.Slicing;
using Lumen.Roslyn.Symbols;
using Lumen.TestSupport;

namespace Lumen.Analysis.Tests.Symbols;

/// <summary>
/// Symbol answers on the Razor Pages fixture's head, with its real change: definition,
/// hover, references, implementations, callers, bases, search, lenses and file semantics.
/// </summary>
public sealed class SymbolQueryTests
{
    private const string ExportService = "src/Shop.Web/Services/InvoiceExportService.cs";
    private const string ExportInterface = "src/Shop.Web/Services/IInvoiceExportService.cs";
    private const string InvoiceService = "src/Shop.Web/Services/InvoiceService.cs";
    private const string Migration = "src/Shop.Web/Data/Migrations/20260301120000_InitialCreate.cs";

    private static readonly Lazy<Task<CodeWorkspace>> Head = new(() =>
        CodeWorkspace.BuildAsync(CodeFiles.FromDirectory(Path.Combine(FixtureRepository.FixtureDirectory, "head"))));

    internal static async Task<SymbolQueries> QueriesAsync() =>
        new(await Head.Value, SymbolChange.From(FixtureChange.Value.Snapshot.Files));

    [Fact]
    public async Task DefinitionGoesToTheDeclarationAndSaysItIsInTheChange()
    {
        SymbolQueries queries = await QueriesAsync();

        // _invoices.GetInvoicesForPeriodAsync(…) on line 61.
        DefinitionResult definition = Assert.Single(await queries.DefinitionAsync(ExportService, 61, 40));

        Assert.False(definition.InMetadata);
        Assert.Equal(InvoiceService, definition.Place.Path);
        Assert.Equal(28, definition.Place.Line);
        Assert.Equal(31, definition.Place.Column);
        Assert.Equal("GetInvoicesForPeriodAsync".Length, definition.Place.Length);
        Assert.Equal(CodeSymbolKind.Method, definition.Place.Kind);
        Assert.Equal("Shop.Web.Services.InvoiceService", definition.Place.Container);
        Assert.Contains("GetInvoicesForPeriodAsync(", definition.Place.LineText, StringComparison.Ordinal);
        Assert.True(definition.Place.InChange);
        Assert.True(definition.Place.OnChangedLine);
    }

    [Fact]
    public async Task APartialTypeHasSeveralDefinitionsAndAFrameworkTypeNamesItsAssembly()
    {
        SymbolQueries queries = await QueriesAsync();

        IReadOnlyList<DefinitionResult> parts = await queries.DefinitionAsync(Migration, 9, 25);
        Assert.Equal(2, parts.Count);
        Assert.Contains(parts, d => d.Place.Path.EndsWith("_InitialCreate.Designer.cs", StringComparison.Ordinal));

        // ": Migration" on the same line comes from Entity Framework.
        DefinitionResult external = Assert.Single(await queries.DefinitionAsync(Migration, 9, 43));
        Assert.True(external.InMetadata);
        Assert.Equal("", external.Place.Path);
        Assert.StartsWith("Microsoft.EntityFrameworkCore.Relational ", external.Assembly, StringComparison.Ordinal);
    }

    [Fact]
    public async Task HoverGivesTheSignatureDocumentationAndContainer()
    {
        SymbolQueries queries = await QueriesAsync();

        HoverResult method = (await queries.HoverAsync(ExportService, 61, 40))!;
        Assert.Equal("method", method.KindLabel);
        Assert.StartsWith("Task<List<Invoice>> InvoiceService.GetInvoicesForPeriodAsync(DateOnly from, DateOnly to, bool unpaidOnly", method.Signature, StringComparison.Ordinal);
        Assert.Equal("Shop.Web.Services.InvoiceService", method.ContainingType);
        Assert.Equal("Shop.Web.Services", method.Namespace);
        Assert.False(method.InMetadata);

        // _logger.LogWarning on line 64: an extension method with its XML doc from the package.
        HoverResult external = (await queries.HoverAsync(ExportService, 64, 22))!;
        Assert.Equal("extension method", external.KindLabel);
        Assert.True(external.InMetadata);
        Assert.StartsWith("Microsoft.Extensions.Logging.Abstractions", external.Assembly, StringComparison.Ordinal);
        Assert.Contains("warning", external.Documentation.Summary, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(external.Documentation.Parameters, p => p.Key == "logger");

        // <inheritdoc /> on the override follows to Migration.Up.
        HoverResult inherited = (await queries.HoverAsync(Migration, 12, 33))!;
        Assert.Contains("Up(MigrationBuilder migrationBuilder)", inherited.Signature, StringComparison.Ordinal);
        Assert.NotEqual("", inherited.Documentation.Summary);

        Assert.Null(await queries.HoverAsync(ExportService, 60, 0));
    }

    [Fact]
    public async Task ReferencesStreamWithProgressAndCarryTheChange()
    {
        SymbolQueries queries = await QueriesAsync();
        List<UsageProgress> reports = new List<UsageProgress>();
        Collect progress = new Collect(reports);

        (Microsoft.CodeAnalysis.ISymbol Symbol, IReadOnlyList<Usage> Usages) found = (await queries.FindUsagesAsync(ExportInterface, 5, 20, UsageSearch.References, progress))!.Value;

        Assert.Equal("IInvoiceExportService", found.Symbol.Name);
        Usage definition = Assert.Single(found.Usages, u => u.Kind == UsageKind.Definition);
        Assert.Equal(ExportInterface, definition.Place.Path);
        List<Usage> references = found.Usages.Where(u => u.Kind == UsageKind.Reference).ToList();
        Assert.Equal(4, references.Count);
        Assert.Contains(references, r => r.Place.Path == "src/Shop.Web/Program.cs" && r.Enclosing == "top-level statements");
        Assert.Contains(references, r => r.Place.Path == ExportService && r.Enclosing.Contains("InvoiceExportService", StringComparison.Ordinal));
        Assert.All(references, r => Assert.Equal(queries.Change.InChange(r.Place.Path), r.Place.InChange));
        Assert.Equal(4, reports.SelectMany(r => r.Found).Count());
        Assert.True(reports[^1].Searched > 0);
    }

    [Fact]
    public async Task ImplementationsCallersAndBasesGoBothWays()
    {
        SymbolQueries queries = await QueriesAsync();

        IReadOnlyList<Usage> implementations = (await queries.FindUsagesAsync(ExportInterface, 7, 45, UsageSearch.Implementations, null))!.Value.Usages;
        Usage implementation = Assert.Single(implementations);
        Assert.Equal(UsageKind.Implementation, implementation.Kind);
        Assert.Equal(ExportService, implementation.Place.Path);

        IReadOnlyList<Usage> callers = (await queries.FindUsagesAsync(InvoiceService, 28, 35, UsageSearch.Callers, null))!.Value.Usages;
        Usage call = Assert.Single(callers);
        Assert.Equal(UsageKind.Call, call.Kind);
        Assert.Equal(61, call.Place.Line);
        Assert.StartsWith("LoadRowsAsync(", call.Enclosing, StringComparison.Ordinal);

        IReadOnlyList<Usage> bases = (await queries.FindUsagesAsync(ExportService, 10, 15, UsageSearch.Bases, null))!.Value.Usages;
        Assert.Equal(ExportInterface, Assert.Single(bases).Place.Path);

        IReadOnlyList<Usage> overridden = (await queries.FindUsagesAsync(Migration, 12, 33, UsageSearch.Bases, null))!.Value.Usages;
        Assert.True(Assert.Single(overridden).InMetadata);
    }

    [Fact]
    public async Task SearchMatchesCamelHumpsBestFirst()
    {
        SymbolQueries queries = await QueriesAsync();

        IReadOnlyList<SymbolPlace> humps = await queries.SearchAsync("GIFP", 10);
        Assert.Equal("GetInvoicesForPeriodAsync(DateOnly, DateOnly, bool, CancellationToken)", Assert.Single(humps).Name);

        IReadOnlyList<SymbolPlace> exact = await queries.SearchAsync("ExportFile", 10);
        Assert.Equal("ExportFile", exact[0].Name);
        Assert.Equal(CodeSymbolKind.Record, exact[0].Kind);
    }

    [Fact]
    public async Task LensesCountReferencesInsideAndOutsideTheChange()
    {
        SymbolQueries queries = await QueriesAsync();

        IReadOnlyList<MemberLens> lenses = await queries.LensesAsync(InvoiceService);

        MemberLens lens = Assert.Single(lenses, l => l.Name == "GetInvoicesForPeriodAsync");
        Assert.Equal(1, lens.References);
        Assert.Equal(0, lens.OutsideChange);
        Assert.All(lenses, l => Assert.InRange(l.OutsideChange, 0, l.References));
    }

    [Fact]
    public async Task FileSemanticsClassifyNavigateOutlineAndFold()
    {
        SymbolQueries queries = await QueriesAsync();

        FileSemantics file = (await queries.FileAsync(ExportService))!;

        Assert.Equal("Shop.Web", file.Project);
        Assert.Contains(file.Classifications, c => c.Line == 61 && c.Column == 39 && c.Classification == "method name");
        Assert.Contains(file.Classifications, c => c.Line == 61 && c.Classification == "keyword - control");
        Assert.All(file.Classifications, c => Assert.True(c.Length > 0));
        NavigableRun toSource = Assert.Single(file.Navigable, n => n.Line == 61 && n.Column == 39);
        Assert.Equal(NavigationTarget.Source, toSource.Target);
        Assert.Equal((InvoiceService, 28), (toSource.Place!.Path, toSource.Place.Line));
        Assert.Contains(file.Navigable, n => n.Line == 61 && n.Target == NavigationTarget.Metadata && n.Assembly.StartsWith("System.", StringComparison.Ordinal));
        Assert.Equal(("InvoiceExportService", CodeSymbolKind.Class, 0), (file.Outline[0].Name, file.Outline[0].Kind, file.Outline[0].Depth));
        Assert.Contains(file.Outline, o => o.Name == "LoadRowsAsync" && o.Kind == CodeSymbolKind.Method && o.Depth == 1 && o.Line == 59 && o.EndLine == 68);
        Assert.Contains(file.Folds, f => f.Kind == CodeFoldKind.Usings && f.StartLine == 1);
        Assert.Contains(file.Folds, f => f.Kind == CodeFoldKind.Block && f.StartLine == 59 && f.EndLine == 68);
    }

    [Fact]
    public async Task AFileOutsideTheWorkspaceHasNoAnswers()
    {
        SymbolQueries queries = await QueriesAsync();

        Assert.Null(await queries.FileAsync("src/Shop.Web/Pages/Missing.cshtml"));
        Assert.Null(await queries.FileAsync("nowhere.cs"));
        Assert.Empty(await queries.DefinitionAsync("nowhere.cs", 1, 0));
    }

    private sealed class Collect(List<UsageProgress> reports) : IProgress<UsageProgress>
    {
        public void Report(UsageProgress value)
        {
            lock (reports)
            {
                reports.Add(value);
            }
        }
    }
}
