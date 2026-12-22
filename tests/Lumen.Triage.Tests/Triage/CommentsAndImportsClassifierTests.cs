using Lumen.Domain;
using Lumen.Triage.Tests.Support;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Lumen.Triage.Tests.Triage;

public class CommentsAndImportsClassifierTests
{
    private const string Base = """
        using System;
        using System.Linq;

        namespace Shop;

        public class Order
        {
            // Sums the lines.
            public int Total(int[] lines) => lines.Sum();
        }
        """;

    [Fact]
    public void ChangedLineCommentIsCommentsOnly()
    {
        HunkTriage hunk = TriageHarness.Single(Base, Base.Replace("// Sums the lines.", "// Sums every order line.", StringComparison.Ordinal));

        Assert.Equal(ChangeClass.CommentsOnly, hunk.Class);
        Assert.Equal(FoldKind.Mechanical, hunk.Fold);
        Assert.Equal(["comments only"], hunk.Reasons);
    }

    [Fact]
    public void AddedDocCommentIsCommentsOnly()
    {
        string head = Base.Replace("    // Sums the lines.\n", "    // Sums the lines.\n    /// <summary>The order total.</summary>\n", StringComparison.Ordinal);

        HunkTriage hunk = TriageHarness.Single(Base, head);

        Assert.Equal(ChangeClass.CommentsOnly, hunk.Class);
        Assert.Equal(["comments and doc comments only"], hunk.Reasons);
    }

    [Theory]
    [InlineData("// Sums the lines.\n    public int Total(int[] lines) => lines.Sum();", "// Sums the lines twice.\n    public int Total(int[] lines) => lines.Sum() * 2;")]
    [InlineData("    public int Total", "    // public int Total")]
    public void ACommentEditThatAlsoChangesCodeIsNotCommentsOnly(string from, string to)
    {
        Assert.Contains(from, Base, StringComparison.Ordinal);
        Assert.Equal(ChangeClass.BehaviourChange, TriageHarness.Single(Base, Base.Replace(from, to, StringComparison.Ordinal)).Class);
    }

    [Theory]
    [InlineData("using System.Linq;", "using System.Linq;\nusing System.Text;", FoldKind.Open, "usings added: System.Text|name binding may change")]
    [InlineData("using System;\n", "", FoldKind.Open, "usings removed: System|name binding may change")]
    [InlineData("using System;\nusing System.Linq;", "using System.Linq;\nusing System;", FoldKind.Mechanical, "usings reordered")]
    public void ChangedUsingsAreImportsOnlyAndOnlyAReorderFolds(string from, string to, FoldKind fold, string reasons)
    {
        HunkTriage hunk = TriageHarness.Single(Base, Base.Replace(from, to, StringComparison.Ordinal));

        Assert.Equal(ChangeClass.ImportsOnly, hunk.Class);
        Assert.Equal(fold, hunk.Fold);
        Assert.Equal(reasons.Split('|'), hunk.Reasons);
    }

    [Fact]
    public void AddedImportThatChangesExtensionResolutionCannotBeSkipped()
    {
        const string before = """
            using A;
            class C { public int Result() => "value".Value(); }
            namespace A { public static class Extensions { public static int Value<T>(this T value) => 1; } }
            namespace B { public static class Extensions { public static int Value(this string value) => 2; } }
            """;
        string after = "using B;\n" + before;

        static string BoundNamespace(string text)
        {
            SyntaxTree tree = CSharpSyntaxTree.ParseText(text);
            CSharpCompilation compilation = CSharpCompilation.Create("ImportProof", [tree], [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
            InvocationExpressionSyntax call = tree.GetRoot().DescendantNodes().OfType<InvocationExpressionSyntax>().Single();
            IMethodSymbol symbol = Assert.IsAssignableFrom<IMethodSymbol>(compilation.GetSemanticModel(tree).GetSymbolInfo(call).Symbol);
            return symbol.ContainingNamespace.ToDisplayString();
        }

        Assert.Equal("A", BoundNamespace(before));
        Assert.Equal("B", BoundNamespace(after));
        HunkTriage hunk = TriageHarness.Single(before, after);
        Assert.Equal(ChangeClass.ImportsOnly, hunk.Class);
        Assert.Equal(FoldKind.Open, hunk.Fold);
        Assert.Contains("name binding may change", hunk.Reasons);
    }

    [Fact]
    public void NearMissUsingPlusCodeChangeIsNotImportsOnly()
    {
        const string before = "using System;\nclass C\n{\n    int X => 1;\n}\n";
        const string after = "using System;\nusing System.Text;\nclass C\n{\n    int X => 2;\n}\n";

        Assert.Equal(ChangeClass.BehaviourChange, TriageHarness.Single(before, after).Class);
    }

    [Theory]
    [InlineData("using Json = System.Text.Json.JsonSerializer;")]
    [InlineData("using static System.Math;")]
    [InlineData("global using System.Text;")]
    public void AliasStaticAndGlobalUsingsAreNotImportsOnly(string directive)
    {
        HunkTriage hunk = TriageHarness.Single(Base, Base.Replace("using System.Linq;", "using System.Linq;\n" + directive, StringComparison.Ordinal));

        Assert.Equal(ChangeClass.BehaviourChange, hunk.Class);
    }
}
