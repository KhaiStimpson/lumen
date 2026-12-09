using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>The C# reader walks each file once; these pin what that walk must still see.</summary>
public sealed class CSharpReaderTests
{
    [Fact]
    public void AVeryDeeplyNestedExpressionIsReadWithoutRunningOutOfStack()
    {
        // 20,000 chained `+` nest far deeper than recursion could safely follow.
        string sum = string.Join(" + ", Enumerable.Range(0, 20_000).Select(i => $"Part{i}.Value"));
        string text = $"namespace Shop; public sealed class Totals {{ public int All() => {sum}; }}";

        CSharpFile file = CSharpReader.Read("Totals.cs", text);

        MemberInfo member = Assert.Single(Assert.Single(file.Types).Members);
        Assert.Contains("Part0", member.Names);
        Assert.Contains("Part19999", member.Names);
        Assert.Contains("Value", member.Accessed);
    }

    [Fact]
    public void NestedTypesAndMembersSeeOnlyTheirOwnNodes()
    {
        const string text = """
            namespace Shop;
            public sealed class Outer(IClock clock)
            {
                public Order Make() => new Order(clock.Now);
                public sealed class Inner
                {
                    public Invoice Bill() { var x = new Invoice(); return x.Total; }
                }
            }
            """;

        CSharpFile file = CSharpReader.Read("Outer.cs", text);

        TypeInfo outer = file.Types.Single(t => t.Name == "Outer");
        TypeInfo inner = file.Types.Single(t => t.Name == "Outer.Inner");

        // An outer type's sets include its nested types' nodes, as DescendantNodes did; a member's include only its own.
        Assert.Equal(["Order", "Invoice"], outer.Constructed);
        Assert.Equal(["Invoice"], inner.Constructed);
        Assert.Equal(["Order"], outer.Members.Single(m => m.Name == "Make").Constructed);
        Assert.Equal(["Now"], outer.Members.Single(m => m.Name == "Make").Accessed);
        Assert.Equal(["Total"], inner.Members.Single(m => m.Name == "Bill").Accessed);
        Assert.Contains("clock", outer.Members.Single(m => m.Name == "Make").Names);
        Assert.DoesNotContain("x", inner.Names);
    }
}
