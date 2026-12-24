using System.Text;
using System.Text.Json;
using Lumen.Code.Symbols;
using Lumen.TestSupport;
using Lumen.Triage.Tests.Slicing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Triage.Tests.Symbols;

/// <summary>What a workspace keeps, reads late or lets go of, and that its answers don't change for it.</summary>
public sealed class WorkspaceMemoryTests : IDisposable
{
    private const string Service = "src/Shop.Web/Services/InvoiceService.cs";
    private const string View = "src/Shop.Web/Pages/Orders/Edit.cshtml";

    private readonly string _folder = Directory.CreateTempSubdirectory("lumen-memory-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public async Task ATrimmedWorkspaceGivesTheSameAnswersFromNothingCompiled()
    {
        using CodeWorkspace workspace = await FixtureAsync();
        await workspace.WebReadyAsync();
        string before = await AnswersAsync(Queries(workspace));
        Assert.Contains(workspace.Solution.Projects, p => p.TryGetCompilation(out _));

        Assert.True(workspace.Trim());

        Assert.DoesNotContain(workspace.Solution.Projects, p => p.TryGetCompilation(out _));
        Assert.Equal(before, await AnswersAsync(Queries(workspace)));
    }

    [Fact]
    public async Task ThereIsNothingToTrimUntilSomethingIsCompiled()
    {
        using CodeWorkspace workspace = await FixtureAsync();
        await workspace.WebReadyAsync();

        Assert.False(workspace.Trim());

        await Queries(workspace).FileAsync(Service);
        Assert.True(workspace.Trim());
        Assert.False(workspace.Trim());
    }

    [Fact]
    public async Task AQueryUnderWayFinishesInTheSolutionItStartedWith()
    {
        using CodeWorkspace workspace = await FixtureAsync();
        await workspace.WebReadyAsync();
        SymbolQueries started = Queries(workspace);
        ISymbol symbol = Assert.Single(await started.SymbolsAtAsync(Service, 28, 31));
        IReadOnlyList<Usage> before = await started.ReferencesAsync(symbol, null, CancellationToken.None);
        Assert.True(before.Count > 1);

        Assert.True(workspace.Trim());

        Assert.Equal(before, await started.ReferencesAsync(symbol, null, CancellationToken.None));
    }

    [Fact]
    public async Task ASurveyLeavesNothingCompiledBehind()
    {
        using CodeWorkspace workspace = await FixtureAsync();

        ResolutionSurvey survey = await ResolutionSurvey.RunAsync(workspace, TimeSpan.FromMinutes(5));

        Assert.True(survey.All.Identifiers > 0);
        Assert.DoesNotContain(workspace.Solution.Projects, p => p.TryGetCompilation(out _));
    }

    [Theory]
    [InlineData("")]
    [InlineData("class A { }\r\n// h\u00e9llo \u4e16\u754c \ud83d\ude00\n\u2028\u0085end")]
    [InlineData("half a pair \ud83d and the other \ude00")]
    public void PackedTextComesBackExactly(string text)
    {
        string large = string.Concat(Enumerable.Repeat(text, 5_000));

        Assert.Equal(text, PackedText.Of(text).ToString());
        Assert.Equal(large, PackedText.Of(large).ToString());
        Assert.Equal(large.Length, PackedText.Of(large).Length);
    }

    [Fact]
    public async Task RoslynReadsAPackedTextAsItReadsTheString()
    {
        string text = "class A\r\n{\n    string S => \"h\u00e9llo \ud83d\ude00\";\r}\u2028// end";
        TextLoader loader = new PackedTextLoader(PackedText.Of(text), "A.cs");
        SourceText expected = SourceText.From(text, Encoding.UTF8);

        SourceText packed = (await loader.LoadTextAndVersionAsync(new LoadTextOptions(SourceHashAlgorithm.Sha1), CancellationToken.None)).Text;

        Assert.Equal(text, packed.ToString());
        Assert.True(packed.ContentEquals(expected));
        Assert.Equal(expected.GetChecksum(), packed.GetChecksum());
        Assert.Equal(expected.Lines.Select(l => l.SpanIncludingLineBreak), packed.Lines.Select(l => l.SpanIncludingLineBreak));
        Assert.Equal(text, (await CSharpSyntaxTree.ParseText(packed).GetRootAsync()).ToFullString());
    }

    [Fact]
    public void AnAssemblyIsReadWhenItIsCompiledAgainstAndItsFileIsNotKeptOpen()
    {
        string path = Path.Combine(_folder, "Vendor.dll");
        PortableExecutableReference reference = AssemblyOnDisk.At(path);

        File.WriteAllBytes(path, Vendor());
        File.WriteAllText(Path.ChangeExtension(path, ".xml"), """
            <doc><members><member name="T:Vendor.Thing"><summary>What Contoso sells.</summary></member></members></doc>
            """);
        CSharpCompilation compilation = Using(reference);

        Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        Assert.Contains("What Contoso sells.", compilation.GetTypeByMetadataName("Vendor.Thing")!.GetDocumentationCommentXml(), StringComparison.Ordinal);
        Assert.Same(reference, AssemblyOnDisk.At(path));
        File.Delete(path);
    }

    [Fact]
    public void AnAssemblyThatCannotBeReadIsLeftOutOfTheCompilation()
    {
        string garbage = Path.Combine(_folder, "Garbage.dll");
        File.WriteAllText(garbage, "not an assembly");
        string good = Path.Combine(_folder, "Vendor.dll");
        File.WriteAllBytes(good, Vendor());

        CSharpCompilation compilation = Using(AssemblyOnDisk.At(garbage), AssemblyOnDisk.At(Path.Combine(_folder, "Absent.dll")), AssemblyOnDisk.At(good));

        Assert.Equal(["CS0006", "CS0009"], compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error).Select(d => d.Id).Order());
        Assert.Equal(SymbolKind.NamedType, compilation.GetTypeByMetadataName("Vendor.Thing")!.Kind);
    }

    private static async Task<CodeWorkspace> FixtureAsync() =>
        await CodeWorkspace.BuildAsync(CodeFiles.FromDirectory(Path.Combine(FixtureRepository.FixtureDirectory, "head")));

    private static SymbolQueries Queries(CodeWorkspace workspace) => new(workspace, SymbolChange.From(FixtureChange.Value.Snapshot.Files));

    private static async Task<string> AnswersAsync(SymbolQueries queries)
    {
        (UsageSubject Subject, IReadOnlyList<Usage> Usages)? usages = await queries.SearchUsagesAsync(Service, 28, 31, UsageSearch.References, null);
        Assert.NotNull(usages);
        return JsonSerializer.Serialize(new object?[]
        {
            await queries.FileAsync(Service),
            await queries.FileAsync(View),
            await queries.HoverAsync(Service, 28, 31),
            await queries.LensesAsync(Service),
            usages.Value.Usages,
        });
    }

    private static byte[] Vendor()
    {
        using MemoryStream stream = new();
        Assert.True(Compilation("Vendor", "namespace Vendor { public class Thing { } }").Emit(stream).Success);
        return stream.ToArray();
    }

    private static CSharpCompilation Using(params MetadataReference[] references) =>
        Compilation("App", "class App { Vendor.Thing Thing; }").AddReferences(references);

    private static CSharpCompilation Compilation(string name, string source) => CSharpCompilation.Create(
        name,
        [CSharpSyntaxTree.ParseText(source)],
        [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
}
