using System.Collections.Concurrent;
using Lumen.Code.Symbols;
using Lumen.Engine.Symbols;

namespace Lumen.Engine.Tests;

/// <summary>A review's workspaces are lent out, let go and built again, whatever runs at the same time.</summary>
public sealed class SymbolSourceTests
{
    private const string FilePath = "src/Greeter.cs";
    private readonly ShiftedTime _time = new();
    private int _builds;

    [Fact]
    public async Task AQueryKeepsTheWorkspaceItReadsUntilItIsDone()
    {
        using SymbolSource source = Start(BuildAsync);
        SymbolLease lease = (await source.HeadAsync(CancellationToken.None))!;
        CodeWorkspace held = lease.Queries.Workspace;

        Assert.True(source.Release());

        Assert.Equal("Greeter", await OutlineAsync(lease));
        Assert.NotEmpty(held.Solution.Projects);
        lease.Dispose();
        lease.Dispose();
        Assert.Empty(held.Solution.Projects);

        using SymbolLease again = (await source.HeadAsync(CancellationToken.None))!;
        Assert.NotSame(held, again.Queries.Workspace);
        Assert.Equal("Greeter", await OutlineAsync(again));
        Assert.Equal(2, _builds);
    }

    [Fact]
    public async Task ABuildLetGoBeforeItEndsIsStoppedAndSaysNothing()
    {
        TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
        List<string?> told = [];
        bool slow = true;
        using SymbolSource source = Start(
            async ct =>
            {
                if (slow)
                {
                    using CancellationTokenRegistration registration = ct.Register(stopped.SetResult);
                    await Task.Delay(Timeout.Infinite, ct);
                }

                return await BuildAsync(ct);
            },
            (_, problem, _) => told.Add(problem));

        Assert.True(source.Release());
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30));
        slow = false;

        using SymbolLease lease = (await source.HeadAsync(CancellationToken.None))!;
        Assert.Equal("Greeter", await OutlineAsync(lease));
        Assert.Null(source.Problem);
        await UntilAsync(() => told.Count == 1);
        Assert.Null(told[0]);
    }

    [Fact]
    public async Task ABuildThatEndsAfterItsReviewWasDroppedIsDisposed()
    {
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        CodeWorkspace? late = null;
        SymbolSource source = Start(async _ =>
        {
            await finish.Task;
            return late = await BuildAsync(CancellationToken.None);
        });

        source.Dispose();
        finish.SetResult();

        await UntilAsync(() => late is not null && !late.Solution.Projects.Any());
        Assert.Null(await source.HeadAsync(CancellationToken.None));
        Assert.Null(await source.BaseAsync(CancellationToken.None));
        Assert.Equal(1, _builds);
    }

    [Fact]
    public async Task SomeoneWaitingForABuildThatIsLetGoStillGetsTheirAnswer()
    {
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SymbolSource source = Start(async ct =>
        {
            await finish.Task.WaitAsync(ct);
            return await BuildAsync(ct);
        });
        Task<SymbolLease?> waiting = source.HeadAsync(CancellationToken.None);

        source.Release();
        finish.SetResult();

        using SymbolLease lease = (await waiting)!;
        Assert.Equal("Greeter", await OutlineAsync(lease));
    }

    [Fact]
    public async Task TheBaseGoesOnlyOnceItHasNotBeenReadForAWhile()
    {
        using SymbolSource source = Start(BuildAsync);
        DateTimeOffset Ago(int minutes) => _time.GetUtcNow() - TimeSpan.FromMinutes(minutes);
        SymbolLease reading = (await source.BaseAsync(CancellationToken.None))!;
        _time.Advance(TimeSpan.FromHours(1));

        Assert.False(source.ReleaseBaseUnused(Ago(10)), "It is being read.");
        reading.Dispose();
        Assert.False(source.ReleaseBaseUnused(Ago(10)), "It was read just now.");
        _time.Advance(TimeSpan.FromMinutes(11));
        Assert.True(source.ReleaseBaseUnused(Ago(10)));
        Assert.False(source.ReleaseBaseUnused(Ago(10)));

        Assert.NotNull(await source.Completion);
        using SymbolLease again = (await source.BaseAsync(CancellationToken.None))!;
        Assert.Equal("Greeter", await OutlineAsync(again));
    }

    [Fact]
    public async Task AWorkspaceIsUnusedOnceNobodyHasReadItForAWhile()
    {
        using SymbolSource source = Start(BuildAsync);
        DateTimeOffset Ago(int minutes) => _time.GetUtcNow() - TimeSpan.FromMinutes(minutes);
        SymbolLease reading = (await source.HeadAsync(CancellationToken.None))!;
        CodeWorkspace workspace = reading.Queries.Workspace;
        _time.Advance(TimeSpan.FromHours(1));

        Assert.Empty(source.Unused(Ago(3)));
        reading.Dispose();
        Assert.Empty(source.Unused(Ago(3)));
        _time.Advance(TimeSpan.FromMinutes(4));

        Assert.Same(workspace, Assert.Single(source.Unused(Ago(3))));
        await workspace.WebReadyAsync();
        workspace.Trim();
        using SymbolLease again = (await source.HeadAsync(CancellationToken.None))!;
        Assert.Equal("Greeter", await OutlineAsync(again));
    }

    [Fact]
    public async Task QueriesAnswerWhileWorkspacesComeAndGo()
    {
        using SymbolSource source = Start(BuildAsync);
        using CancellationTokenSource done = new();
        Task releasing = Task.Run(async () =>
        {
            while (!done.IsCancellationRequested)
            {
                source.Release();
                await Task.Delay(1);
            }
        });

        string[] answers = await Task.WhenAll(Enumerable.Range(0, 200).Select(i => Task.Run(async () =>
        {
            using SymbolLease? lease = i % 2 == 0 ? await source.HeadAsync(CancellationToken.None) : await source.BaseAsync(CancellationToken.None);
            await Task.Yield();
            return await OutlineAsync(lease!);
        })));
        await done.CancelAsync();
        await releasing;

        Assert.All(answers, a => Assert.Equal("Greeter", a));
    }

    [Fact]
    public async Task ABuildLetGoDoesNotAnnounceItselfOverTheOneThatReplacedIt()
    {
        TaskCompletionSource first = new(TaskCreationOptions.RunContinuationsAsynchronously);
        ConcurrentQueue<string> announced = new();
        int heads = 0;
        using SymbolSource source = Start(
            async ct =>
            {
                if (Interlocked.Increment(ref heads) > 1)
                {
                    throw new IOException("The second build fails.");
                }

                await first.Task;
                return await BuildAsync(CancellationToken.None);
            },
            (workspace, _, _) => announced.Enqueue(workspace is null ? "none" : "ready"));
        Task<SymbolLease?> waiting = source.HeadAsync(CancellationToken.None);
        await UntilAsync(() => Volatile.Read(ref heads) == 1);
        source.Release();
        Assert.Null(await source.HeadAsync(CancellationToken.None));

        first.SetResult();
        using SymbolLease? lease = await waiting;
        Assert.Equal("Greeter", await OutlineAsync(lease!));
        await UntilAsync(() => !announced.IsEmpty);
        await Task.Delay(200);

        Assert.Equal(["none"], announced);
    }

    [Fact]
    public async Task ABuildLetGoSaysHowFarItIsOnlyUntilAnotherReplacesIt()
    {
        List<WorkspaceBuild> builds = [];
        List<string> said = [];
        TaskCompletionSource finish = new(TaskCreationOptions.RunContinuationsAsynchronously);
        using SymbolSource source = SymbolSource.Start(
            async build =>
            {
                lock (builds)
                {
                    builds.Add(build);
                }

                await finish.Task;
                return await BuildAsync(build.Stop);
            },
            SymbolChange.None,
            build => BuildAsync(build.Stop),
            SymbolChange.None,
            _time);
        await UntilAsync(() => Started() == 1);

        source.Release();
        builds[0].UnlessReplaced(() => said.Add("let go"));
        source.Resume();
        await UntilAsync(() => Started() == 2);
        builds[0].UnlessReplaced(() => said.Add("replaced"));
        builds[1].UnlessReplaced(() => said.Add("current"));
        finish.SetResult();

        Assert.Equal(["let go", "current"], said);

        int Started()
        {
            lock (builds)
            {
                return builds.Count;
            }
        }
    }

    private SymbolSource Start(Func<CancellationToken, Task<CodeWorkspace>> head, Action<CodeWorkspace?, string?, TimeSpan>? built = null) =>
        SymbolSource.Start(build => head(build.Stop), SymbolChange.None, build => BuildAsync(build.Stop), SymbolChange.None, _time, headBuilt: built);

    private async Task<CodeWorkspace> BuildAsync(CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _builds);
        CodeFiles files = new("", [FilePath], (wanted, _) => Task.FromResult<IReadOnlyDictionary<string, string>>(wanted.ToDictionary(p => p, _ => "class Greeter { }")));
        return await CodeWorkspace.BuildAsync(files, cancellationToken: cancellationToken);
    }

    private static async Task<string> OutlineAsync(SymbolLease lease) =>
        Assert.Single((await lease.Queries.FileAsync(FilePath, CancellationToken.None))!.Outline).Name;

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 600 && !condition(); i++)
        {
            await Task.Delay(50);
        }

        Assert.True(condition());
    }
}
