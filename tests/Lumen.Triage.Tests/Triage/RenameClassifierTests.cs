using Lumen.Domain;
using Lumen.Triage.Tests.Support;

namespace Lumen.Triage.Tests.Triage;

public class RenameClassifierTests
{
    private const string Service = """
        namespace Shop;

        public class OrderService
        {
            private readonly int rate = 2;

            public int Price(int qty)
            {
                var subtotal = qty * rate;
                return Round(subtotal);
            }

            // Rounds to cents.
            private int Round(int value)
            {
                return value / 100 * 100;
            }
        }
        """;

    private static string Rename(string text, string from, string to) =>
        System.Text.RegularExpressions.Regex.Replace(text, $@"\b{from}\b", to);

    [Fact]
    public void RenamedLocalIsPureRename()
    {
        HunkTriage hunk = TriageHarness.Single(Service, Rename(Service, "subtotal", "gross"));

        Assert.Equal(ChangeClass.Rename, hunk.Class);
        Assert.Equal(FoldKind.Mechanical, hunk.Fold);
        Assert.Equal(["pure rename `subtotal`→`gross`"], hunk.Reasons);
        Assert.NotNull(hunk.GroupId);
    }

    [Fact]
    public void RenamedPrivateMethodAcrossHunksIsOneGroup()
    {
        string padded = Service.Replace("    // Rounds to cents.", string.Concat(Enumerable.Repeat("    // spacer\n", 10)) + "    // Rounds to cents.", StringComparison.Ordinal);

        TriageResult result = TriageHarness.Run(new TestFile("src/OrderService.cs", padded, Rename(padded, "Round", "RoundToCents")));

        Assert.Equal(2, result.Hunks.Count);
        Assert.All(result.Hunks, h => Assert.Equal(ChangeClass.Rename, h.Class));
        TriageGroup group = Assert.Single(result.Groups);
        Assert.Equal("Renamed `Round`→`RoundToCents`", group.Title);
        Assert.Equal(2, group.Members.Count);
    }

    [Fact]
    public void RenamedTypeAcrossFilesIsOneGroup()
    {
        const string decl = "namespace Shop;\n\npublic class Basket\n{\n    public Basket() { }\n}\n";
        const string use = "namespace Shop;\n\npublic class Checkout\n{\n    private readonly Basket basket = new Basket();\n}\n";

        TriageResult result = TriageHarness.Run(
            new TestFile("src/Basket.cs", decl, Rename(decl, "Basket", "Cart")),
            new TestFile("src/Checkout.cs", use, Rename(use, "Basket", "Cart")));

        Assert.All(result.Hunks, h => Assert.Equal(ChangeClass.Rename, h.Class));
        TriageGroup group = Assert.Single(result.Groups);
        Assert.Equal(["src/Basket.cs", "src/Checkout.cs"], group.Members.Select(m => m.Path));
    }

    [Fact]
    public void DocCommentFollowingTheRenameIsStillPureRename()
    {
        string head = Rename(Service, "Round", "RoundToCents").Replace("// Rounds to cents.", "// RoundToCents rounds to cents.", StringComparison.Ordinal);
        string basis = Service.Replace("// Rounds to cents.", "// Round rounds to cents.", StringComparison.Ordinal);

        HunkTriage hunk = TriageHarness.Single(basis, head);

        Assert.Equal(ChangeClass.Rename, hunk.Class);
    }

    /// <summary>What was edited, then the code before and after.</summary>
    public static TheoryData<string, string, string> NearMisses => new()
    {
        { "a changed literal beside the rename", Service, Rename(Service, "subtotal", "gross").Replace("qty * rate", "qty * rate + 1", StringComparison.Ordinal) },
        {
            "one name becoming two",
            Service,
            Service.Replace("var subtotal = qty * rate;", "var gross = qty * rate;", StringComparison.Ordinal).Replace("return Round(subtotal);", "return Round(net);", StringComparison.Ordinal)
        },
        { "a use left on the old name", Service, Service.Replace("var subtotal = qty * rate;", "var gross = qty * rate;\n        var subtotal = gross;", StringComparison.Ordinal) },
        { "a new name that hides the field `rate`", Service, Rename(Service, "subtotal", "rate") },
        { "two names swapped", "class C\n{\n    int M(int a, int b)\n    {\n        return a - b;\n    }\n}\n", "class C\n{\n    int M(int a, int b)\n    {\n        return b - a;\n    }\n}\n" },
        { "an enum member", "enum Status\n{\n    Open,\n    Closed,\n}\n", "enum Status\n{\n    Open,\n    Shut,\n}\n" },
        { "a member declared outside the pull request", "class C\n{\n    void M() => System.Console.Out.WriteLine();\n}\n", "class C\n{\n    void M() => System.Console.Error.WriteLine();\n}\n" },
    };

    [Theory]
    [MemberData(nameof(NearMisses))]
    public void ANearMissStaysReviewable(string edit, string before, string after)
    {
        ChangeClass found = TriageHarness.Single(before, after).Class;

        Assert.True(found == ChangeClass.BehaviourChange, $"{edit}: {found}");
    }

    [Theory]
    [InlineData("Price", "Cost")]
    [InlineData("qty", "quantity")]
    public void PublicMemberOrPublicParameterRenameStaysReviewable(string from, string to)
    {
        Assert.Equal(ChangeClass.BehaviourChange, TriageHarness.Single(Service, Rename(Service, from, to)).Class);
    }

    [Theory]
    [InlineData("class C { void M() { int count = 1; System.Console.WriteLine(nameof(count)); } }", "count", "total")]
    [InlineData("class Old { string Name() => typeof(Old).Name; }", "Old", "New")]
    public void RenameThatChangesAnObservedNameStaysReviewable(string before, string from, string to)
    {
        Assert.Equal(ChangeClass.BehaviourChange, TriageHarness.Single(before, Rename(before, from, to)).Class);
    }
}
