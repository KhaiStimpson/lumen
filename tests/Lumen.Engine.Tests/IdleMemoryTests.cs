using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Hosting;
using Lumen.Engine.Sessions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>When the engine gives memory back: after a load or a release, and never in the middle of anything.</summary>
public sealed class IdleMemoryTests : IAsyncLifetime
{
    private const long Megabyte = 1024 * 1024;

    private readonly EngineSession _engine = new();
    private readonly ManualTime _time = new();
    private readonly CountedHeap _heap = new();
    private GatedCheckout _checkout = null!;

    private PullRequestSessionManager Sessions => _engine.Services.GetRequiredService<PullRequestSessionManager>();

    private EngineWork Work => _engine.Services.GetRequiredService<EngineWork>();

    public async ValueTask InitializeAsync()
    {
        _checkout = new GatedCheckout(WorkerScenario.CreateCheckout(Path.Combine(_engine.DataDirectory, "checkout")));
        await _engine.StartAsync(workspace: new FakeWorkspace(_checkout), configure: services =>
        {
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(_time));
            services.Replace(ServiceDescriptor.Singleton<ManagedHeap>(_heap));
            services.Replace(ServiceDescriptor.Singleton(new SessionLifetime { CheckEvery = TimeSpan.FromDays(1) }));
        });

        // The service sets its timer on its own thread, some time after the engine has started.
        await UntilAsync(() =>
        {
            _time.Advance(TimeSpan.FromSeconds(5));
            return _heap.Looks > 0;
        });
    }

    public async ValueTask DisposeAsync() => await _engine.DisposeAsync();

    [Fact]
    public async Task ALargeLoadIsCollectedOnceItIsOverAndOnlyOnce()
    {
        _heap.Allocated = 3_000 * Megabyte;
        await LookAsync();
        _heap.Allocated = 5_000 * Megabyte;
        await LookAsync();
        await LookAsync(expected: 0, allocating: true);

        await LookAsync(expected: 1);
        await LookAsync(expected: 1);

        _heap.Allocated += 5_000 * Megabyte;
        await LookAsync();
        await LookAsync(expected: 2);
    }

    [Fact]
    public async Task ASmallLoadIsNotWorthAPause()
    {
        _heap.Allocated = 200 * Megabyte;
        await LookAsync();

        await LookAsync(expected: 0);
    }

    [Fact]
    public async Task ALoadWaitingForGitIsNotInterruptedAndIsCollectedAfterwards()
    {
        _checkout.Diff = new TaskCompletionSource();
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        using AsyncServerStreamingCall<PullRequestEvent> watch = Watch(42, cts.Token);
        await _checkout.Waiting.WaitAsync(cts.Token);
        _heap.Allocated = 5_000 * Megabyte;
        await LookAsync();

        await LookAsync(expected: 0);

        _checkout.Diff.SetResult();
        await QuietAsync();
        await LookAsync(expected: 1);
    }

    [Fact]
    public async Task ASymbolBuildNobodyWaitsForIsNotInterrupted()
    {
        PullRequestSession session = await OpenAsync(42);
        _checkout.BaseListing = new TaskCompletionSource();
        using CancellationTokenSource asking = new();
        Task<Symbols.SymbolLease?> asked = session.Symbols!.BaseAsync(asking.Token);
        await _checkout.Waiting.WaitAsync(TestContext.Current.CancellationToken);
        await asking.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => asked);
        _heap.Allocated = 5_000 * Megabyte;
        await LookAsync();

        await LookAsync(expected: 0);

        _checkout.BaseListing.SetResult();
        await QuietAsync();
        await LookAsync(expected: 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ViewsStillBeingReadForAWorkspaceLetGoCountAsWork(bool fromBase)
    {
        PullRequestKey key = new(new RepositoryRef("acme", "billing"), 44);
        using PullRequestSession session = new(new PullRequestTarget(key), _time);
        Domain.PullRequestSnapshot snapshot = new(key, "base", "head", "base", new PullRequestMetadata("Views", "sam", "open", false, "main", "views", "", null, _time.GetUtcNow()), [], []);
        using Symbols.SymbolSource source = _engine.Services.GetRequiredService<Symbols.SymbolLoader>().Start(session, snapshot, new ViewsCheckout());
        await source.Completion;
        Task reading;
        using (Symbols.SymbolLease lease = (await (fromBase ? source.BaseAsync(CancellationToken.None) : source.HeadAsync(CancellationToken.None)))!)
        {
            reading = lease.Queries.Workspace.WebReadyAsync(CancellationToken.None);
        }

        Assert.True(source.Release());
        Assert.False(reading.IsCompleted, "The views were read too soon for this to show anything.");
        while (Work.IsUnderWay)
        {
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }

        Assert.True(reading.IsCompleted);
    }

    [Fact]
    public async Task AQueryIsNotInterrupted()
    {
        PullRequestSession session = await OpenAsync(42);
        _checkout.BaseFile = new TaskCompletionSource();
        PullRequestRef pr = new() { Owner = session.Key.Repository.Owner, Name = session.Key.Repository.Name, Number = 42 };
        using AsyncUnaryCall<SourceFile> call = _engine.Client.GetSourceFileAsync(new GetSourceFileRequest { PullRequest = pr, Path = "src/Unchanged.cs", FromBase = true });
        await _checkout.Waiting.WaitAsync(TestContext.Current.CancellationToken);
        _heap.Allocated = 5_000 * Megabyte;
        await LookAsync();

        await LookAsync(expected: 0);

        _checkout.BaseFile.SetResult();
        await QuietAsync();
        await LookAsync(expected: 1);
    }

    [Fact]
    public async Task AReviewLetGoIsCollectedThoughNothingWasAllocated()
    {
        await OpenAsync(42);
        await LookAsync(expected: 0);
        LeaveUntilItsCodeGoes();

        await LookAsync(expected: 1);
        await LookAsync(expected: 1);
    }

    [Fact]
    public async Task AReviewLetGoWhileAnotherLoadsIsCollectedOnceThatIsOver()
    {
        await OpenAsync(42);
        _checkout.Diff = new TaskCompletionSource();
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        using AsyncServerStreamingCall<PullRequestEvent> watch = Watch(43, cts.Token);
        await _checkout.Waiting.WaitAsync(cts.Token);
        LeaveUntilItsCodeGoes();

        await LookAsync(expected: 0);
        await LookAsync(expected: 0);

        _checkout.Diff.SetResult();
        await QuietAsync();
        await LookAsync(expected: 1);
    }

    private AsyncServerStreamingCall<PullRequestEvent> Watch(int number, CancellationToken cancellationToken) =>
        _engine.Client.WatchPullRequest(new WatchPullRequestRequest { PullRequest = new PullRequestRef { Owner = "acme", Name = "billing", Number = number } }, cancellationToken: cancellationToken);

    /// <summary>Opens a review, waits for all of it, and leaves it.</summary>
    private async Task<PullRequestSession> OpenAsync(int number)
    {
        PullRequestKey key = new(new RepositoryRef("acme", "billing"), number);
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(90));
        using (AsyncServerStreamingCall<PullRequestEvent> watch = Watch(number, cts.Token))
        {
            await UntilAsync(() => Sessions.Find(key) is { IsFinished: true, Symbols.Completion.IsCompleted: true });
        }

        await UntilAsync(() => Sessions.Find(key)!.SubscriberCount == 0);
        await QuietAsync();
        return Sessions.Find(key)!;
    }

    private void LeaveUntilItsCodeGoes()
    {
        _time.Advance(new SessionLifetime().KeepCodeFor + TimeSpan.FromSeconds(1));
        Sessions.ReleaseIdle();
    }

    private Task QuietAsync() => UntilAsync(() => !Work.IsUnderWay);

    /// <summary>
    /// Lets the engine look at itself, and with <paramref name="expected"/> checks how often it has collected by then. A
    /// second look starts only once the first is over, collection included.
    /// </summary>
    private async Task LookAsync(int? expected = null, bool allocating = false)
    {
        for (int i = 0; i < 2; i++)
        {
            int looks = _heap.Looks;
            if (allocating)
            {
                _heap.Allocated += 100 * Megabyte;
            }

            _time.Advance(TimeSpan.FromSeconds(5));
            await UntilAsync(() => _heap.Looks > looks);
            if (expected is null)
            {
                return;
            }
        }

        Assert.Equal(expected, _heap.Collections);
    }

    private static async Task UntilAsync(Func<bool> condition)
    {
        for (int i = 0; i < 6_000 && !condition(); i++)
        {
            await Task.Delay(10);
        }

        Assert.True(condition());
    }

    /// <summary>Views enough that reading them takes a while.</summary>
    private sealed class ViewsCheckout : IPullRequestCheckout
    {
        private static readonly string View = string.Concat(Enumerable.Range(0, 400).Select(i => $"<form asp-page=\"/Orders/Edit\"><input id=\"field{i}\" class=\"wide row-{i}\" /> @Model.Total</form>\n"));

        private static readonly IReadOnlyList<string> Paths = [.. Enumerable.Range(0, 200).Select(i => $"src/Shop.Web/Pages/View{i}.cshtml")];

        public string RootPath => "";

        public string BaseSha => "base";

        public string HeadSha => "head";

        public string MergeBaseSha => "base";

        public Task<string> GetDiffAsync(CancellationToken cancellationToken) => Task.FromResult("");

        public Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken) => Task.FromResult<string?>(View);

        public Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken) => Task.FromResult<string?>(View);

        public Task<IReadOnlyList<string>> ListHeadFilesAsync(CancellationToken cancellationToken) => Task.FromResult(Paths);

        public Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>?>(Paths);
    }

    private sealed class CountedHeap : ManagedHeap
    {
        private long _allocated;
        private int _looks;
        private int _collections;

        public long Allocated
        {
            get => Interlocked.Read(ref _allocated);
            set => Interlocked.Exchange(ref _allocated, value);
        }

        public int Looks => Volatile.Read(ref _looks);

        public int Collections => Volatile.Read(ref _collections);

        public override long AllocatedBytes
        {
            get
            {
                long allocated = Allocated;
                Interlocked.Increment(ref _looks);
                return allocated;
            }
        }

        public override void Collect() => Interlocked.Increment(ref _collections);
    }
}
