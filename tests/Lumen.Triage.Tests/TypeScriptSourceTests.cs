using Lumen.Code.TypeScript;
using Lumen.ParseWorker;

namespace Lumen.Triage.Tests;

/// <summary>
/// A pull request's TypeScript is attacker-controlled and its parser is native code, so besides reading real syntax the
/// gate has to give up on files that would hang, exhaust or crash it, and go on with the next one.
/// </summary>
public sealed class TypeScriptSourceTests
{
    private const string OrdersPage = """
        import { useQuery } from '@contoso/queries';
        import type { Order } from '../api/orders';

        interface Props<T extends Order = Order> { readonly initial?: T[] }

        export const OrdersPage = ({ initial }: Props) => {
          const { data } = useQuery<Order[]>({ queryKey: ['orders'], queryFn: () => fetch('/api/orders').then(r => r.json()) });
          return <OrderList orders={data ?? initial!} title="Café 🐕" onOpen={(id: number) => open(`/orders/${id}`)} />;
        };
        """;

    [Fact]
    public void AComponentReadsWithItsNamesAndPlaces()
    {
        TypeScriptTree tree = Parse("src/OrdersPage.tsx", OrdersPage);

        Assert.False(tree.HasErrors);
        Assert.Equal(["'@contoso/queries'", "'../api/orders'"], TextsOf(tree, "import_statement", "source"));
        Assert.Equal(["OrderList"], TextsOf(tree, "jsx_self_closing_element", "name"));

        // After an accent and an emoji: offsets are characters, not bytes.
        Assert.Contains("onOpen={(id: number) => open(`/orders/${id}`)}", TextsOf(tree, "jsx_attribute", null));
    }

    [Theory]
    [InlineData("a.ts", "const x = <Order>value;", false)]
    [InlineData("a.mts", "const x = <Order>value;", false)]
    [InlineData("a.cts", "const x = <Order>value;", false)]
    [InlineData("a.TSX", "const x = <Order>value</Order>;", false)]
    [InlineData("a.jsx", "const x = <Order>value</Order>;", false)]
    [InlineData("a.ts", "const x = <Order>value</Order>;", true)]
    [InlineData("a.jsx", "const x: number = 1;", true)]
    public void TheExtensionDecidesTheGrammar(string path, string text, bool hasErrors) =>
        Assert.Equal(hasErrors, Parse(path, text).HasErrors);

    [Theory]
    [InlineData("a.js")]
    [InlineData("a.cs")]
    [InlineData("ts")]
    public void OtherFilesAreNotRead(string path)
    {
        Assert.False(TypeScriptSource.IsTypeScript(path));
        Assert.Null(Read(path, "const x = 1;"));
    }

    [Fact]
    public void AFileWithABrokenPartStillReadsTheRest()
    {
        TypeScriptTree tree = Parse("a.ts", "import { a } from './a';\nconst = = ;\nexport function total() { return a; }\n");

        Assert.True(tree.HasErrors);
        Assert.Equal(["total"], TextsOf(tree, "function_declaration", "name"));
    }

    [Fact]
    public void AnEmptyFileIsAnEmptyTree()
    {
        TypeScriptTree tree = Parse("a.ts", "");

        Assert.False(tree.HasErrors);
        Assert.Empty(tree.Children(0));
    }

    [Theory]
    [InlineData("a.jsx", false)]
    [InlineData("a.tsx", true)]
    public void AnglesAroundANameCompareInJavaScriptAndGiveATypeInTypeScript(string path, bool isCall) =>
        Assert.Equal(isCall, Parse(path, "const x = a < b > (c);").Nodes.Any(n => n.Kind == "call_expression"));

    [Fact]
    public void AFileIsReadUpToTheDeepestNestingAndNotPastIt()
    {
        // The file, the declaration and the declarator are around the parentheses.
        static string Nested(int depth) => "const x = " + Repeat("(", depth - 3) + "1" + Repeat(")", depth - 3) + ";";

        Assert.False(Parse("a.ts", Nested(ParseLimits.MaxDepth)).HasErrors);
        Assert.Null(Read("a.ts", Nested(ParseLimits.MaxDepth + 1)));
    }

    [Fact]
    public void AFileIsReadUpToTheSizeLimitAndNotPastIt()
    {
        Assert.NotNull(Read("a.ts", new string(' ', ParseLimits.MaxChars)));
        Assert.Null(Read("a.ts", new string(' ', ParseLimits.MaxChars + 1)));
    }

    [Fact]
    public void AFileThatWouldTakeMinutesIsGivenUpOnAndTheNextOneIsRead()
    {
        Assert.Null(TypeScriptSource.Parse("a.ts", Repeat("'", 100_000), TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));

        Assert.False(Parse("a.tsx", OrdersPage).HasErrors);
    }

    [Fact]
    public void AFileThatWouldTakeGigabytesIsGivenUpOnAndTheNextOneIsRead()
    {
        // The time limit is out of the way: only the worker's memory limit can end this one.
        Assert.Null(TypeScriptSource.Parse("a.tsx", Repeat("f<a,", 25_000), TimeSpan.FromMinutes(5), TestContext.Current.CancellationToken));

        Assert.False(Parse("a.tsx", OrdersPage).HasErrors);
    }

    [Fact]
    public async Task CancellingStopsAParseThatIsRunning()
    {
        // Neither limit ends this file, so only the cancellation can.
        using CancellationTokenSource cancel = new(TimeSpan.FromMilliseconds(500));
        Task parse = Task.Run(() => TypeScriptSource.Parse("a.ts", Repeat("'", 100_000), TimeSpan.FromMinutes(5), cancel.Token), TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => parse.WaitAsync(TimeSpan.FromSeconds(60), TestContext.Current.CancellationToken));
    }

    public static TheoryData<string> AnswersThatAreNoTree() => new()
    {
        "a root that doesn't cover every node",
        "a node outside the text",
        "a child outside its parent",
        "a sibling with another node's parent",
        "a subtree that ends past its parent's",
        "a kind the grammar doesn't have",
    };

    [Theory]
    [MemberData(nameof(AnswersThatAreNoTree))]
    public void AnAnswerThatIsNoTreeOverTheTextIsRefused(string fault)
    {
        WireNode root = new(0, 5, -1, 3, 0, 0, 1);
        WireNode first = new(0, 2, 0, 2, 0, 0, 1);
        WireNode second = new(2, 5, 0, 3, 0, 0, 1);
        WireNode[] wire = fault switch
        {
            "a root that doesn't cover every node" => [root with { After = 2 }, first, second],
            "a node outside the text" => [root with { End = 6 }, first, second],
            "a child outside its parent" => [root with { End = 4 }, first, second],
            "a sibling with another node's parent" => [root, first, second with { Parent = 1 }],
            "a subtree that ends past its parent's" => [root, first, second with { After = 4 }],
            "a kind the grammar doesn't have" => [root, first, second with { Kind = 1 }],
            _ => throw new ArgumentOutOfRangeException(nameof(fault)),
        };

        Assert.Equal(3, TypeScriptTree.FromWire("a = b", [root, first, second], ["node"], [""], hasErrors: false).Nodes.Count);
        Assert.Throws<InvalidDataException>(() => TypeScriptTree.FromWire("a = b", wire, ["node"], [""], hasErrors: false));
    }

    [Fact]
    public void DamagedFilesNeverGiveATreeThatIsOutOfShape()
    {
        const string junk = "<>(){}[]`'\"/*\\$=;:,.\0\ud83d\n";
        Random random = new(42);
        for (int run = 0; run < 400; run++)
        {
            string text = OrdersPage;
            for (int edit = 0; edit < 8; edit++)
            {
                int at = random.Next(text.Length);
                int length = Math.Min(random.Next(30), text.Length - at);
                text = random.Next(3) switch
                {
                    0 => text.Remove(at, length),
                    1 => text.Insert(at, text.Substring(at, length)),
                    _ => text.Insert(at, junk[random.Next(junk.Length)].ToString()),
                };
            }

            AssertWellFormed(Parse(run % 2 == 0 ? "a.tsx" : "a.ts", text));
        }
    }

    [Fact]
    public void FilesAreReadInParallel()
    {
        int expected = Parse("a.tsx", OrdersPage).Nodes.Count;

        Parallel.For(0, 500, _ => Assert.Equal(expected, Parse("a.tsx", OrdersPage).Nodes.Count));
    }

    /// <summary>Walking down from the root meets every node once, in order: none is skipped or shared.</summary>
    private static void AssertWellFormed(TypeScriptTree tree)
    {
        List<int> met = [];
        Stack<int> next = new([0]);
        while (next.TryPop(out int node))
        {
            met.Add(node);
            foreach (int child in tree.Children(node).Reverse())
            {
                Assert.Equal(node, tree.Nodes[child].Parent);
                next.Push(child);
            }
        }

        Assert.Equal(Enumerable.Range(0, tree.Nodes.Count), met);
    }

    private static List<string> TextsOf(TypeScriptTree tree, string kind, string? field) =>
        [.. Enumerable.Range(0, tree.Nodes.Count).Where(i => tree.Nodes[i].Kind == kind).Select(i => tree.TextOf(field is null ? i : tree.Child(i, field)!.Value).ToString())];

    private static TypeScriptTree Parse(string path, string text)
    {
        TypeScriptTree? tree = Read(path, text);
        Assert.NotNull(tree);
        return tree;
    }

    private static TypeScriptTree? Read(string path, string text) => TypeScriptSource.Parse(path, text, TestContext.Current.CancellationToken);

    private static string Repeat(string unit, int count) => string.Concat(Enumerable.Repeat(unit, count));
}
