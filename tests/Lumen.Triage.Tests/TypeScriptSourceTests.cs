using Lumen.Code.TypeScript;

namespace Lumen.Triage.Tests;

/// <summary>
/// A pull request's TypeScript is attacker-controlled and its parser is native code, so besides reading real syntax the
/// gate has to refuse, in time, what would hang the engine or overflow a reader's stack.
/// </summary>
public sealed class TypeScriptSourceTests
{
    private const string OrdersPage = """
        import { useQuery } from '@tanstack/react-query';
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
        Assert.Equal(["'@tanstack/react-query'", "'../api/orders'"], TextsOf(tree, "import_statement", "source"));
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
    public void TheExtensionDecidesWhetherAnglesAreACastOrAnElement(string path, string text, bool hasErrors) =>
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

    public static TheoryData<string> DeepShapes() => new()
    {
        "const x = a" + Repeat(".b()", 50_000) + ";",
        "const x = a" + Repeat(" + a", 100_000) + ";",
        "type T = " + Repeat("A extends B ? C : ", 20_000) + "D;",
        "const x = " + Repeat("(", 5_000) + "1" + Repeat(")", 5_000) + ";",
        "const x = " + Repeat("<a>", 5_000) + Repeat("</a>", 5_000) + ";",
    };

    [Theory]
    [MemberData(nameof(DeepShapes))]
    public void AFileNestedTooDeepToWalkIsNotRead(string text) => Assert.Null(Read("a.tsx", text));

    [Theory]
    [InlineData("'")]
    [InlineData("@#%^")]
    public void AFileThatWouldTakeMinutesIsGivenUpOn(string unit) =>
        Assert.Null(TypeScriptSource.Parse("a.ts", Repeat(unit, 100_000), TimeSpan.FromMilliseconds(200), TestContext.Current.CancellationToken));

    [Fact]
    public void AFileOverTheSizeLimitIsNotRead() => Assert.Null(Read("a.ts", new string(' ', TypeScriptSource.MaxChars + 1)));

    [Fact]
    public async Task CancellingStopsAParseThatIsRunning()
    {
        using CancellationTokenSource cancel = new();
        Task parse = Task.Run(() => TypeScriptSource.Parse("a.ts", Repeat("'", 100_000), TimeSpan.FromMinutes(5), cancel.Token), TestContext.Current.CancellationToken);
        await cancel.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => parse.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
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

    private static void AssertWellFormed(TypeScriptTree tree)
    {
        Assert.Equal(-1, tree.Nodes[0].Parent);
        Assert.Equal(tree.Nodes.Count, tree.Nodes[0].After);
        for (int i = 0; i < tree.Nodes.Count; i++)
        {
            TypeScriptNode node = tree.Nodes[i];
            Assert.InRange(node.Start, 0, node.End);
            Assert.InRange(node.End, node.Start, tree.Text.Length);
            foreach (int child in tree.Children(i))
            {
                Assert.Equal(i, tree.Nodes[child].Parent);
                Assert.InRange(tree.Nodes[child].Start, node.Start, node.End);
                Assert.InRange(tree.Nodes[child].End, node.Start, node.End);
            }
        }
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
