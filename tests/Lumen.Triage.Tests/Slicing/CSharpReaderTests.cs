using Lumen.Code.Slicing;

namespace Lumen.Triage.Tests.Slicing;

/// <summary>The C# reader walks each file once; these pin what that walk must still see.</summary>
public sealed class CSharpReaderTests
{
    [Fact]
    public void AVeryDeeplyNestedExpressionIsReadWithoutRunningOutOfStack()
    {
        // 20,000 chained `+` nest far deeper than recursion could safely follow.
        string sum = string.Join(" + ", Enumerable.Range(0, 20_000).Select(i => $"Part{i}.Value"));
        string text = $"namespace Shop; public sealed class TotalsModel {{ public int OnGet() => {sum}; }}";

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
            public sealed class Outer(IClock clock) : Controller
            {
                public Order Make() => new Order(clock.Now);
                public sealed class Inner : Controller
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
        Assert.Equal(["Now"], outer.Members.Single(m => m.Name == "Make").Accessed);
        Assert.Equal(["Total"], inner.Members.Single(m => m.Name == "Bill").Accessed);
        Assert.Contains("clock", outer.Members.Single(m => m.Name == "Make").Names);
        Assert.DoesNotContain("x", inner.Names);
    }

    [Fact]
    public void OnlyMembersARequestCanEnterThroughSayWhatTheyUse()
    {
        const string text = """
            public static class Orders
            {
                public static void Map(WebApplication app) => app.MapGet("/orders", List);
                private static Order List(ShopDb db) => db.Orders.First();
                private static Order Newest(ShopDb db) => db.Orders.Last();
            }
            public sealed class IndexModel(ShopDb db) : PageModel
            {
                public Order OnGet() => db.Orders.First();
                private Order Newest() => db.Orders.Last();
            }
            """;

        CSharpFile file = CSharpReader.Read("Orders.cs", text);

        TypeInfo endpoints = file.Types.Single(t => t.Name == "Orders");
        TypeInfo page = file.Types.Single(t => t.Name == "IndexModel");
        Assert.Equal(["Order", "ShopDb"], endpoints.Members.Single(m => m.Name == "List").Names);
        Assert.Contains("Orders", page.Members.Single(m => m.Name == "OnGet").Accessed);
        Assert.Contains("db", page.Members.Single(m => m.Name == "OnGet").Names);
        Assert.All(file.Types, t => Assert.Empty(t.Members.Single(m => m.Name == "Newest").Names));
        Assert.Contains("Last", endpoints.Accessed);
    }
}
