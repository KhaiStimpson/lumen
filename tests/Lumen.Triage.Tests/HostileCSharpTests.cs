using Lumen.Code;
using Lumen.Code.Flags;
using Lumen.Code.Slicing;
using Lumen.Code.Triage;
using Lumen.Domain;
using Lumen.TestSupport;
using Lumen.Triage.Tests.Support;
using Microsoft.CodeAnalysis;

namespace Lumen.Triage.Tests;

/// <summary>
/// A pull request's C# is attacker-controlled. Roslyn's parser recurses without a stack guard on some shapes (generic
/// argument scans, parentheses, interpolations, patterns, nested <c>#if</c>, doc-comment XML), and a stack overflow
/// kills the engine outright. Such files are not parsed: they read as a file with an error, and everything else still works.
/// </summary>
public sealed class HostileCSharpTests
{
    public static TheoryData<string> DeepShapes() => new()
    {
        "class C { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " }",
        "class C { void M() { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " } }",
        "class C { bool X = " + string.Concat(Enumerable.Repeat("a < ", 100_000)) + "b; }",
        "class C { int X = " + new string('(', 20_000) + "1" + new string(')', 20_000) + "; }",
        "class C { " + new string('(', 20_000) + " }",
        "class C { string X = " + string.Concat(Enumerable.Repeat("$\"{", 5_000)) + "1" + new string('}', 5_000) + "\"; }",
        "class C { bool X = a is " + string.Concat(Enumerable.Repeat("not ", 50_000)) + "null; }",
        "class C { int[] F = " + new string('[', 50_000) + new string(']', 50_000) + "; }",
        string.Concat(Enumerable.Repeat("#if A\n", 50_000)) + string.Concat(Enumerable.Repeat("#endif\n", 50_000)) + "class C { }",
        "/// " + string.Concat(Enumerable.Repeat("<a>", 20_000)) + "\nclass C { }",
    };

    [Theory]
    [MemberData(nameof(DeepShapes))]
    public void APathologicallyNestedFileReadsAsAFileWithAnErrorInsteadOfOverflowingTheStack(string text)
    {
        SyntaxTree tree = TypeFactsExtractor.Parse("src/Deep.cs", text);

        Assert.Contains(tree.GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
        Assert.Empty(TypeFactsExtractor.Extract("src/Deep.cs", text, isTest: false));
        Assert.Null(CodeFingerprint.Of(text));
        Assert.Empty(CSharpReader.Read("src/Deep.cs", text).Types);
    }

    [Fact]
    public void ADeepFileDoesNotStopTheOtherFilesFromLinking()
    {
        Dictionary<string, string> sources = new()
        {
            ["src/Orders/IOrderStore.cs"] = "namespace Contoso.Orders; public interface IOrderStore { }",
            ["src/Orders/OrderStore.cs"] = "namespace Contoso.Orders; public sealed class OrderStore : IOrderStore { }",
            ["src/Orders/Deep.cs"] = "class Deep { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " }",
        };

        FileLink link = Assert.Single(CodeLinkFinder.Find(sources));

        Assert.Equal(new FileLink("src/Orders/OrderStore.cs", "src/Orders/IOrderStore.cs", LinkKind.Implements), link);
    }

    [Fact]
    public void RedFlagDetectionSurvivesADeepFile()
    {
        string head = "class C { void M() { " + string.Concat(Enumerable.Repeat("a<", 20_000)) + " } }";
        PullRequestSnapshot snapshot = TestDiffs.Snapshot(TestDiffs.RewrittenFile("src/Deep.cs", "class C { }", head));
        TriageSources sources = new(new Dictionary<string, string> { ["src/Deep.cs"] = "class C { }" }, new Dictionary<string, string> { ["src/Deep.cs"] = head });

        Assert.Empty(RedFlags.Detect(snapshot, sources, new ReviewSettings()));
    }

    [Fact]
    public void NoFixtureFileIsTooDeepToRead()
    {
        string fixtures = Path.GetDirectoryName(FixtureRepository.FixtureDirectory)!;
        List<string> files = Directory.EnumerateFiles(fixtures, "*.cs", SearchOption.AllDirectories).ToList();

        Assert.NotEmpty(files);
        Assert.All(files, f => Assert.False(CSharpSource.IsTooDeep(File.ReadAllText(f)), f));
    }

    [Fact]
    public void OrdinaryNestingIsRead()
    {
        string text = "class C { int X = " + new string('(', 60) + "1" + new string(')', 60) + "; Dictionary<string, List<Tuple<int, Func<int, bool>>>> F; bool G = a < b && c < d && e < f; }";

        Assert.False(CSharpSource.IsTooDeep(text));
        Assert.DoesNotContain(TypeFactsExtractor.Parse("src/C.cs", text).GetDiagnostics(), d => d.Severity == DiagnosticSeverity.Error);
    }
}
