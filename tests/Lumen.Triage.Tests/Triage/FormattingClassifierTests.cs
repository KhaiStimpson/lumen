using Lumen.Domain;
using Lumen.Triage.Tests.Support;

namespace Lumen.Triage.Tests.Triage;

public class FormattingClassifierTests
{
    private const string Base = """
        namespace Shop;

        public class Order
        {
            public int Total(int a, int b)
            {
                var sum = a + b;
                return sum * 2;
            }

            public string Label => "total: " + Total(1, 2);
        }
        """;

    [Fact]
    public void ReindentedAndReflowedCodeIsFormatting()
    {
        string head = Base
            .Replace("var sum = a + b;", "var sum =\n                a + b;", StringComparison.Ordinal)
            .Replace("return sum * 2;", "return sum*2;", StringComparison.Ordinal);

        HunkTriage hunk = TriageHarness.Single(Base, head);

        Assert.Equal(ChangeClass.Formatting, hunk.Class);
        Assert.Equal(FoldKind.Mechanical, hunk.Fold);
        Assert.Equal(["formatting only"], hunk.Reasons);
    }

    [Fact]
    public void AddedBlankLineIsFormatting()
    {
        string head = Base.Replace("        return sum * 2;", "\n        return sum * 2;", StringComparison.Ordinal);

        Assert.Equal(ChangeClass.Formatting, TriageHarness.Single(Base, head).Class);
    }

    [Fact]
    public void NearMissOneChangedLiteralIsNotFormatting()
    {
        string head = Base
            .Replace("var sum = a + b;", "var sum =  a + b;", StringComparison.Ordinal)
            .Replace("return sum * 2;", "return sum * 3;", StringComparison.Ordinal);

        HunkTriage hunk = TriageHarness.Single(Base, head);

        Assert.Equal(ChangeClass.BehaviourChange, hunk.Class);
        Assert.NotEqual(FoldKind.Mechanical, hunk.Fold);
    }

    /// <summary>What was edited, then the code before and after.</summary>
    public static TheoryData<string, string, string> NearMisses => new()
    {
        { "tokens in another order", Base, Base.Replace("var sum = a + b;", "var sum = b + a;", StringComparison.Ordinal) },
        { "whitespace inside a string", Base, Base.Replace("\"total: \"", "\"total:  \"", StringComparison.Ordinal) },
        {
            "whitespace inside a multi-line raw string",
            "class Q\n{\n    const string Sql = \"\"\"\n        select *\n        from orders\n        \"\"\";\n}\n",
            "class Q\n{\n    const string Sql = \"\"\"\n        select *\n          from orders\n        \"\"\";\n}\n"
        },
        { "a preprocessor condition", "class C\n{\n#if DEBUG\n    int X;\n#endif\n}\n", "class C\n{\n#if  RELEASE\n    int X;\n#endif\n}\n" },
        {
            "a comment opened over code",
            "class C\n{\n    int X; /* note */\n    int Y;\n    int Z; /* end */\n}\n",
            "class C\n{\n    int X; /* note\n    int Y;\n    int Z; /* end */\n}\n"
        },
        { "a file that does not parse", "class C {\n    int X;\n", "class C {\n        int X;\n" },
    };

    [Theory]
    [MemberData(nameof(NearMisses))]
    public void ANearMissIsNotFormatting(string edit, string before, string after)
    {
        ChangeClass found = TriageHarness.Single(before, after).Class;

        Assert.True(found == ChangeClass.BehaviourChange, $"{edit}: {found}");
    }

    [Fact]
    public void ChangedCommentIsNotFormatting()
    {
        const string before = "class C\n{\n    // keeps totals\n    int X;\n}\n";
        string after = before.Replace("keeps totals", "keeps grand totals", StringComparison.Ordinal);

        Assert.NotEqual(ChangeClass.Formatting, TriageHarness.Single(before, after).Class);
    }

    [Fact]
    public void WithoutSourcesNothingIsProven()
    {
        string head = Base.Replace("return sum * 2;", "return sum*2;", StringComparison.Ordinal);
        PullRequestSnapshot snapshot = TestDiffs.Snapshot(TriageHarness.Diff("src/A.cs", Base, head));

        HunkTriage hunk = Assert.Single(Lumen.Code.Triage.RoslynTriage.CreatePipeline().Run(snapshot).Hunks);

        Assert.Equal(ChangeClass.BehaviourChange, hunk.Class);
    }

    [Fact]
    public void OnlyTheFormattingHunkIsSkippedWhenAnotherHunkChangesBehaviour()
    {
        const string before = "class C\n{\n    int A() => 1;\n\n\n\n\n\n\n\n\n\n    int B() => 2;\n}\n";
        string after = before.Replace("int A() => 1;", "int A()  =>  1;", StringComparison.Ordinal).Replace("=> 2;", "=> 3;", StringComparison.Ordinal);

        IReadOnlyList<HunkTriage> hunks = TriageHarness.Run(new TestFile("src/C.cs", before, after)).Hunks;

        Assert.Equal(2, hunks.Count);
        Assert.Equal(ChangeClass.Formatting, hunks[0].Class);
        Assert.Equal(ChangeClass.BehaviourChange, hunks[1].Class);
    }

    [Fact]
    public void NonCSharpFilesAreNotClassified()
    {
        HunkTriage hunk = TriageHarness.Single("a: 1\nb: 2\n", "a: 1\n  b: 2\n", "config.yaml");

        Assert.Equal(ChangeClass.BehaviourChange, hunk.Class);
    }
}
