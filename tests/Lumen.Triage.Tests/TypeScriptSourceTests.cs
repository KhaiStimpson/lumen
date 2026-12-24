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
    public void AFileThatWouldTakeMinutesIsStoppedByTheClock()
    {
        using ParseWorkerProcess worker = new(TestContext.Current.CancellationToken);
        using CancellationTokenSource stop = new(TimeSpan.FromMilliseconds(300));

        Assert.Null(worker.Parse(ScriptGrammar.TypeScript, Repeat("'", 100_000), stop.Token));

        // Ended, that is, and not an answer that refuses the file: a worker that answers can be used again.
        Assert.False(worker.IsUsable);
    }

    [Fact]
    public void AFileThatWouldTakeGigabytesIsStoppedByTheMemoryLimitAlone()
    {
        using ParseWorkerProcess worker = new(TestContext.Current.CancellationToken);

        Assert.Null(worker.Parse(ScriptGrammar.Tsx, Repeat("f<a,", 25_000), TestContext.Current.CancellationToken));
        Assert.False(worker.IsUsable);
    }

    [Fact]
    public void AStoppedOrDeadWorkerIsReplacedAndAWorkingOneKept()
    {
        List<ParseWorkerProcess> started = [];
        using ParseWorkerPool pool = new(1, stop =>
        {
            started.Add(new ParseWorkerProcess(stop));
            return started[^1];
        }, TimeProvider.System);
        TypeScriptTree? Read(string text, TimeSpan limit) => pool.Parse(ScriptGrammar.TypeScript, text, limit, TestContext.Current.CancellationToken);

        Assert.NotNull(Read("const x = 1;", TimeSpan.FromMinutes(1)));
        Assert.NotNull(Read("const x = 1;", TimeSpan.FromMinutes(1)));
        Assert.Single(started);

        Assert.Null(Read(Repeat("'", 100_000), TimeSpan.FromMilliseconds(300)));
        Assert.NotNull(Read("const x = 1;", TimeSpan.FromMinutes(1)));
        Assert.Equal(2, started.Count);

        started[1].Kill();
        Assert.True(SpinWait.SpinUntil(() => started[1].HasExited, TimeSpan.FromSeconds(30)));
        Assert.NotNull(Read("const x = 1;", TimeSpan.FromMinutes(1)));
        Assert.Equal(3, started.Count);
    }

    [Fact]
    public void WorkersThatNoFileNeedsAnyMoreAreEndedAndStartedAgainForTheNextOne()
    {
        List<ParseWorkerProcess> started = [];
        ManualTimer time = new();
        using ParseWorkerPool pool = new(1, stop =>
        {
            started.Add(new ParseWorkerProcess(stop));
            return started[^1];
        }, time);
        TypeScriptTree? Read() => pool.Parse(ScriptGrammar.TypeScript, "const x = 1;", TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        Assert.NotNull(Read());
        Assert.Equal(ParseWorkerPool.MaxIdle, time.Due);
        Assert.NotNull(Read());
        ParseWorkerProcess worker = Assert.Single(started);
        Assert.True(worker.IsUsable);

        time.Fire();

        Assert.False(worker.IsUsable);
        Assert.NotNull(Read());
        Assert.Equal(2, started.Count);
    }

    /// <summary>One timer that goes off when told to.</summary>
    private sealed class ManualTimer : TimeProvider, ITimer
    {
        private TimerCallback? _callback;

        public TimeSpan Due { get; private set; }

        public void Fire() => _callback!(null);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            _callback = callback;
            Change(dueTime, period);
            return this;
        }

        public bool Change(TimeSpan dueTime, TimeSpan period)
        {
            Due = dueTime;
            return true;
        }

        public void Dispose()
        {
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void AWorkerThatCannotStartLeavesTheFileUnread()
    {
        using ParseWorkerPool pool = new(1, _ => throw new EndOfStreamException(), TimeProvider.System);
        using CancellationTokenSource cancelled = new();
        cancelled.Cancel();

        Assert.Null(pool.Parse(ScriptGrammar.TypeScript, "const x = 1;", TimeSpan.FromMinutes(1), TestContext.Current.CancellationToken));
        Assert.Throws<EndOfStreamException>(() => new ParseWorkerProcess(cancelled.Token));
    }

    [Theory]
    [InlineData(false, 10)]
    [InlineData(true, 10)]
    [InlineData(true, 1_500)]
    [InlineData(true, 100_000)]
    public void AWorkerThatDiedWhileIdleIsClearedAwayQuietly(bool usedBefore, int length)
    {
        ParseWorkerProcess worker = new(TestContext.Current.CancellationToken);
        if (usedBefore)
        {
            Assert.NotNull(worker.Parse(ScriptGrammar.TypeScript, "const x = 1;", TestContext.Current.CancellationToken));
        }

        worker.Kill();
        Assert.True(SpinWait.SpinUntil(() => worker.HasExited, TimeSpan.FromSeconds(30)));

        Assert.Null(worker.Parse(ScriptGrammar.TypeScript, new string(' ', length), TestContext.Current.CancellationToken));
        Assert.False(worker.IsUsable);
        worker.Dispose();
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
        "a sibling that starts before the last one ends",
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
            "a sibling that starts before the last one ends" => [root, first, second with { Start = 1 }],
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
    public void FilesReadInParallelEachGetTheirOwnTree() =>
        Parallel.For(0, 500, i =>
        {
            // Another length for each: a tree's places must be those of its own text.
            string name = "x" + new string('y', i);
            Assert.Equal([name], TextsOf(Parse("a.ts", $"function {name}() {{}}"), "function_declaration", "name"));
            Assert.Equal(name.Length + 14, Parse("a.ts", $"function {name}() {{}}").Nodes[0].End);
        });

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
