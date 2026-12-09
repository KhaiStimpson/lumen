using System.Text.Json.Nodes;
using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>The anonymized slicing report over the real engine, for a pull request and for a local branch.</summary>
public sealed class EngineSlicingReportTests : IAsyncLifetime
{
    private static readonly PullRequestRef Pr = new() { Owner = "acme", Name = "billing", Number = 42 };

    private readonly string _pipe = $"lumen-test-{Guid.NewGuid():N}";
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), $"lumen-test-{Guid.NewGuid():N}");
    private readonly Lazy<FixtureRepository> _repo = new(() => FixtureRepository.Create());
    private FakeWorkspace? _workspace;
    private Microsoft.AspNetCore.Builder.WebApplication? _engine;
    private Grpc.Net.Client.GrpcChannel? _channel;

    private ReviewEngine.ReviewEngineClient Client => new(_channel!);

    public async Task InitializeAsync()
    {
        IPullRequestCheckout checkout = WorkerScenario.CreateCheckout(Path.Combine(_dataDir, "checkout"));
        _workspace = new FakeWorkspace(checkout);
        _engine = EngineHost.Build(
            new EngineOptions { PipeName = _pipe, DataDirectory = _dataDir },
            services =>
            {
                services.RemoveAll<IGitHubClient>();
                services.AddSingleton<IGitHubClient>(new FakeGitHub());
                services.RemoveAll<IRepositoryWorkspace>();
                services.AddSingleton<IRepositoryWorkspace>(_workspace);
                services.RemoveAll<Lumen.Storage.ISecretStore>();
                services.AddSingleton<Lumen.Storage.ISecretStore>(new Lumen.Storage.UnavailableSecretStore());
            });
        await _engine.StartAsync();
        _channel = EngineEndpoint.CreateChannel(_pipe);
    }

    public async Task DisposeAsync()
    {
        _channel?.Dispose();
        if (_engine is not null)
        {
            await _engine.StopAsync();
            await _engine.DisposeAsync();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (_repo.IsValueCreated)
        {
            _repo.Value.Dispose();
        }
        try
        {
            Directory.Delete(_dataDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public async Task APullRequestsReportPassesTheCheckAndNamesNothing()
    {
        await WatchAsync(new WatchPullRequestRequest { PullRequest = Pr });

        SlicingReportReply reply = await Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = Pr });

        Assert.True(reply.Passed, $"{reply.LeakField}: {reply.LeakToken} {reply.LeakProblem}");
        Assert.Matches(@"^slicing-report-\d{8}-\d{4}\.json$", reply.SuggestedFileName);
        JsonNode json = JsonNode.Parse(reply.Text)!;
        Assert.Equal("PullRequest", (string?)json["target"]);
        Assert.NotEmpty(json["slices"]!.AsArray());
        Assert.Contains(json["slices"]!.AsArray(), s => (string?)s!["seed"] == "HostedService");
        foreach (string name in new[] { "acme", "billing", "Invoice", "Retry", "Worker", "QueueClaim", "Workers", "reviewer", "feature/retry" })
        {
            Assert.DoesNotContain(name, reply.Text, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task ALocalBranchsReportPassesTheCheckAndSurvivesTheCache()
    {
        LocalBranchRef local = new LocalBranchRef { ClonePath = _repo.Value.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch };
        List<PullRequestEvent> events = await WatchAsync(new WatchPullRequestRequest { Local = local });
        PullRequestRef pr = events.First(e => e.Snapshot is not null).Snapshot.PullRequest;

        SlicingReportReply first = await Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = pr });

        Assert.True(first.Passed, $"{first.LeakField}: {first.LeakToken} {first.LeakProblem}");
        JsonNode json = JsonNode.Parse(first.Text)!;
        Assert.Equal("LocalBranch", (string?)json["target"]);
        Assert.False((bool)json["timings"]!["fromCache"]!);
        Assert.True((int)json["conventions"]!["scripts"]!["viewsWithSectionScripts"]! > 0);
        foreach (string name in new[] { "Shop", "Contoso", "Invoices", "Customers", "ai-change", Path.GetFileName(_repo.Value.Root) })
        {
            Assert.DoesNotContain(name, first.Text, StringComparison.OrdinalIgnoreCase);
        }

        // Re-analysed: the slices come from the cache, with the same slices and reviewed-mark units as the first run, and
        // the index and graph are rebuilt for the report.
        List<PullRequestEvent> reopened = await WatchAsync(new WatchPullRequestRequest { Local = local, Refresh = true });
        static SlicesReady Slices(List<PullRequestEvent> events)
        {
            SlicesReady ready = events.Single(e => e.SlicesReady is not null).SlicesReady.Clone();
            ready.DurationMs = 0;
            return ready;
        }

        Assert.Equal(Slices(events), Slices(reopened));
        SlicingReportReply second = await Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = pr });

        Assert.True(second.Passed, $"{second.LeakField}: {second.LeakToken}");
        JsonNode again = JsonNode.Parse(second.Text)!;
        Assert.True((bool)again["timings"]!["fromCache"]!);
        Assert.Equal(json["diagnostics"]!["byGroup"]!.ToJsonString(), again["diagnostics"]!["byGroup"]!.ToJsonString());
    }

    [Fact]
    public async Task ThePreparedPullRequestIsFetchedAheadOnceAndAnOpenOneIsNot()
    {
        PreparePullRequestRequest prepared = new PreparePullRequestRequest { PullRequest = Pr };
        await Client.PreparePullRequestAsync(prepared);
        await Client.PreparePullRequestAsync(prepared);
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (_workspace!.Prefetched.IsEmpty && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20);
        }

        await Task.Delay(200);
        (PullRequestKey key, string baseSha, string headSha) = Assert.Single(_workspace.Prefetched);
        Assert.Equal(("acme/billing", 42, WorkerScenario.BaseSha, WorkerScenario.HeadSha), (key.Repository.FullName, key.Number, baseSha, headSha));

        // Open: the review is already loaded, so preparing it again fetches nothing more.
        await WatchAsync(new WatchPullRequestRequest { PullRequest = Pr });
        await Client.PreparePullRequestAsync(new PreparePullRequestRequest { PullRequest = new PullRequestRef { Owner = "acme", Name = "billing", Number = 42 } });
        await Task.Delay(200);
        Assert.Single(_workspace.Prefetched);
    }

    [Fact]
    public async Task AReviewThatIsNotOpenHasNoReport()
    {
        RpcException error = await Assert.ThrowsAsync<RpcException>(async () => await Client.GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = Pr }));
        Assert.Equal(StatusCode.NotFound, error.StatusCode);
    }

    private async Task<List<PullRequestEvent>> WatchAsync(WatchPullRequestRequest request)
    {
        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        using AsyncServerStreamingCall<PullRequestEvent> call = Client.WatchPullRequest(request, cancellationToken: cts.Token);
        List<PullRequestEvent> events = new List<PullRequestEvent>();
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            events.Add(evt);
            if (evt.Complete is not null || evt.Failed is not null)
            {
                break;
            }
        }

        Assert.DoesNotContain(events, e => e.Failed is not null);
        return events;
    }
}
