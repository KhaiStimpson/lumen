using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Sessions;
using Lumen.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>What counts as the last look when a review that was closed is opened again.</summary>
public sealed class LastLookTests
{
    [Fact]
    public async Task ACommitThatWasShownIsTheLastLookThoughARefreshFollowsBeforeItIsStored()
    {
        await using EngineSession engine = new();
        using FixtureRepository repo = FixtureRepository.Create();
        ShiftedTime time = new();
        HeldVisitStore visits = new();
        await engine.StartAsync(configure: services =>
        {
            services.Replace(ServiceDescriptor.Singleton<TimeProvider>(time));
            services.Replace(ServiceDescriptor.Singleton<IPullRequestVisitStore>(visits));
        });
        PullRequestSessionManager sessions = engine.Services.GetRequiredService<PullRequestSessionManager>();
        ReviewEngine.ReviewEngineClient client = engine.Client;
        WatchPullRequestRequest request = new() { Local = new LocalBranchRef { ClonePath = repo.Root, BaseRef = "main", HeadRef = FixtureRepository.HeadBranch } };
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(60));
        PullRequestRef pr;
        using (AsyncServerStreamingCall<PullRequestEvent> first = client.WatchPullRequest(request, cancellationToken: deadline.Token))
        {
            await ReadUntilAsync(first, evt => evt.Snapshot is not null, deadline.Token);
            pr = first.ResponseStream.Current.Snapshot.PullRequest;
        }

        PullRequestKey key = new(new RepositoryRef(pr.Owner, pr.Name), pr.Number);
        await UntilAsync(() => sessions.Find(key) is { IsFinished: true, SubscriberCount: 0 });
        time.Advance(TimeSpan.FromHours(3));
        sessions.ReleaseIdle();
        Assert.Null(sessions.Find(key));

        repo.Git("checkout", "-q", FixtureRepository.HeadBranch);
        repo.Git("commit", "-q", "--allow-empty", "-m", "Second head");
        string seen = repo.Git("rev-parse", "HEAD").Trim();
        visits.HoldHead = seen;
        SetMarkedRequest mark = new() { PullRequest = pr, Units = { "src/Shop.Web/Pages/Orders/Edit.cshtml.cs" }, Marked = true };
        RpcException refused = await Assert.ThrowsAsync<RpcException>(async () => await client.SetMarkedAsync(mark, cancellationToken: deadline.Token));
        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);

        using (AsyncServerStreamingCall<PullRequestEvent> reopened = client.WatchPullRequest(request, cancellationToken: deadline.Token))
        {
            await ReadUntilAsync(reopened, evt => evt.Snapshot is not null, deadline.Token);
            Assert.Equal(seen, reopened.ResponseStream.Current.Snapshot.HeadSha);
            await visits.Started.Task.WaitAsync(deadline.Token);
        }

        repo.Git("commit", "-q", "--allow-empty", "-m", "Third head");
        request.Refresh = true;
        using AsyncServerStreamingCall<PullRequestEvent> refreshed = client.WatchPullRequest(request, cancellationToken: deadline.Token);
        await ReadUntilAsync(refreshed, evt => evt.Snapshot is not null, deadline.Token);
        visits.Finish.SetResult();
        await ReadUntilAsync(refreshed, evt => evt.Complete is not null, deadline.Token);
        SinceLastLook since = await client.GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pr }, cancellationToken: deadline.Token);
        Assert.Equal(seen, since.OldHeadSha);
    }

    private static async Task UntilAsync(Func<bool> predicate)
    {
        using CancellationTokenSource deadline = new(TimeSpan.FromSeconds(60));
        while (!predicate())
        {
            await Task.Delay(20, deadline.Token);
        }
    }

    private static async Task ReadUntilAsync(AsyncServerStreamingCall<PullRequestEvent> watch, Func<PullRequestEvent, bool> predicate, CancellationToken ct)
    {
        while (await watch.ResponseStream.MoveNext(ct))
        {
            PullRequestEvent evt = watch.ResponseStream.Current;
            Assert.Null(evt.Failed);
            if (predicate(evt))
            {
                return;
            }
        }

        Assert.Fail("Watch ended before the expected event.");
    }

    private sealed class HeldVisitStore : IPullRequestVisitStore
    {
        private PullRequestVisit? _visit;

        public string? HoldHead { get; set; }

        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public TaskCompletionSource Finish { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task RecordOpenedAsync(ReviewTarget target, string headSha, DateTimeOffset at, CancellationToken cancellationToken)
        {
            if (headSha == HoldHead)
            {
                Started.TrySetResult();
                await Finish.Task.WaitAsync(cancellationToken);
            }

            _visit = new PullRequestVisit(target, at, headSha, null, null);
        }

        public Task RecordReviewedAsync(ReviewTarget target, string headSha, DateTimeOffset at, CancellationToken cancellationToken) => Task.CompletedTask;

        public Task<PullRequestVisit?> GetVisitAsync(ReviewTarget target, CancellationToken cancellationToken) => Task.FromResult(_visit);

        public Task<IReadOnlyDictionary<string, PullRequestVisit>> GetVisitsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyDictionary<string, PullRequestVisit>>(new Dictionary<string, PullRequestVisit>());
    }
}
