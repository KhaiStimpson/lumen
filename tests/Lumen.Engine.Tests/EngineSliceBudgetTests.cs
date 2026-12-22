using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>Slicing past its budget falls back to the file list without holding back the folds or the red flags.</summary>
public sealed class EngineSliceBudgetTests : IAsyncLifetime
{
    private readonly EngineSession _engine = new();
    private readonly FixtureRepository _repo = FixtureRepository.Create();

    public async ValueTask InitializeAsync() => await _engine.StartAsync(configure: services => services.Replace(ServiceDescriptor.Singleton(new Review.ReviewAnalysisOptions { SliceBudget = TimeSpan.Zero })));

    public async ValueTask DisposeAsync()
    {
        await _engine.DisposeAsync();
        _repo.Dispose();
    }

    [Fact]
    public async Task OverBudgetFallsBackToTheFileListAndTheFlagsStillArrive()
    {
        ReviewEngine.ReviewEngineClient client = _engine.Client;
        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(60));
        using AsyncServerStreamingCall<PullRequestEvent> call = client.WatchPullRequest(
            new WatchPullRequestRequest { Local = new LocalBranchRef { ClonePath = _repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } },
            cancellationToken: cts.Token);
        List<PullRequestEvent> events = new();
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            events.Add(evt);
            if (evt.Complete is not null || evt.Failed is not null)
            {
                break;
            }
        }

        SlicesReady ready = Assert.Single(events, e => e.SlicesReady is not null).SlicesReady;
        Assert.True(ready.FellBack);
        Assert.Equal("Slicing took longer than 0 s (it stopped while reading the repository), so the change is shown as a file list.", ready.FallbackReason);
        Assert.Single(events, e => e.TriageReady is not null);
        Assert.NotEmpty(Assert.Single(events, e => e.FlagsReady is not null).FlagsReady.Flags);
        Assert.Single(events, e => e.Complete is not null);
    }
}
