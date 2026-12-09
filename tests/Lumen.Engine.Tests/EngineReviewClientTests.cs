using Google.Protobuf.Collections;
using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Lumen.Engine.Tests;

/// <summary>The review client over the real pipe, with GitHub and git faked.</summary>
public sealed class EngineReviewClientTests : IAsyncLifetime, IDisposable
{
    private static readonly PullRequestRef Pr = new() { Owner = "acme", Name = "billing", Number = 42 };

    private readonly string _pipe = $"lumen-test-{Guid.NewGuid():N}";
    private readonly string _dataDir = Path.Combine(Path.GetTempPath(), $"lumen-test-{Guid.NewGuid():N}");
    private readonly FakeGitHub _gitHub = new();
    private Microsoft.AspNetCore.Builder.WebApplication? _engine;
    private GrpcChannelHolder? _channel;

    private ReviewEngine.ReviewEngineClient Client => _channel!.Client;

    public async Task InitializeAsync()
    {
        IPullRequestCheckout checkout = WorkerScenario.CreateCheckout(Path.Combine(_dataDir, "checkout"));
        _engine = EngineHost.Build(
            new EngineOptions { PipeName = _pipe, DataDirectory = _dataDir, FollowInterval = TimeSpan.FromMilliseconds(200) },
            services =>
            {
                services.RemoveAll<IGitHubClient>();
                services.AddSingleton<IGitHubClient>(_gitHub);
                services.RemoveAll<IRepositoryWorkspace>();
                services.AddSingleton<IRepositoryWorkspace>(new FakeWorkspace(checkout));
                services.RemoveAll<Lumen.Storage.ISecretStore>();
                services.AddSingleton<Lumen.Storage.ISecretStore>(new Lumen.Storage.UnavailableSecretStore());
            });
        await _engine.StartAsync();
        _channel = new GrpcChannelHolder(_pipe);
    }

    public void Dispose() => _channel?.Dispose();

    public async Task DisposeAsync()
    {
        if (_engine is not null)
        {
            await _engine.StopAsync();
            await _engine.DisposeAsync();
        }

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(_dataDir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private sealed class GrpcChannelHolder : IDisposable
    {
        private readonly Grpc.Net.Client.GrpcChannel _channel;

        public GrpcChannelHolder(string pipe)
        {
            _channel = EngineEndpoint.CreateChannel(pipe);
            Client = new ReviewEngine.ReviewEngineClient(_channel);
        }

        public ReviewEngine.ReviewEngineClient Client { get; }

        public void Dispose() => _channel.Dispose();
    }

    // ---------------------------------------------------------------- M1

    private static Domain.InboxItem Item(string repo, int number, string author, DateTimeOffset updated) => new()
    {
        Key = new PullRequestKey(new RepositoryRef(repo.Split('/')[0], repo.Split('/')[1]), number),
        Title = $"PR {number}",
        Author = author,
        UpdatedAt = updated,
        Additions = 10,
        Deletions = 2,
        ChangedFiles = 3,
        Checks = Domain.InboxCheckState.Success,
        Review = Domain.InboxReviewState.Awaiting,
    };

    [Fact]
    public async Task InboxHasThreeSectionsWithEachPullRequestOnceAndUnreadMarkers()
    {
        DateTimeOffset now = DateTimeOffset.UtcNow;
        _gitHub.InboxResults = q => q.Id switch
        {
            "review-requested" => [Item("acme/billing", 42, "sarah-chen", now)],
            "mine" => [Item("acme/web", 7, "reviewer", now)],
            _ => [Item("acme/billing", 42, "sarah-chen", now), Item("acme/billing", 43, "sam", now.AddDays(-1))],
        };
        await Client.UpdateInboxSettingsAsync(new InboxSettings { WatchedRepositories = { "acme/billing" } });

        // Open #42 first, so it is read (until it changes again).
        await CollectUntilAsync(e => e.Complete is not null);
        _gitHub.InboxResults = q => q.Id switch
        {
            "review-requested" => [Item("acme/billing", 42, "sarah-chen", now)],
            "mine" => [Item("acme/web", 7, "reviewer", now)],
            _ => [Item("acme/billing", 42, "sarah-chen", now), Item("acme/billing", 43, "sam", now.AddDays(-1))],
        };

        Contracts.Inbox inbox = await Client.ListInboxAsync(new ListInboxRequest { Refresh = true });

        Assert.Equal(["review-requested", "mine", "watched"], inbox.Sections.Select(s => s.Id));
        Assert.Equal("reviewer", inbox.ViewerLogin);
        Contracts.InboxItem requested = Assert.Single(inbox.Sections[0].Items);
        Assert.Equal(42, requested.PullRequest.Number);
        Assert.False(requested.IsNew);
        Assert.Equal(Contracts.InboxCheckState.Success, requested.Checks);
        Assert.True(inbox.Sections[1].Items.Single().IsNew);
        Contracts.InboxItem watched = Assert.Single(inbox.Sections[2].Items);
        Assert.Equal(43, watched.PullRequest.Number);
        Assert.True(watched.Unread);

        IReadOnlyList<InboxQuery> last = _gitHub.InboxSearches.Last().Queries;
        Assert.Equal("is:open is:pr archived:false repo:acme/billing", last.Single(q => q.Id == "watched").Search);
    }

    [Fact]
    public async Task InboxWithoutWatchedRepositoriesSaysHowToAddThem()
    {
        Contracts.Inbox inbox = await Client.ListInboxAsync(new ListInboxRequest { Refresh = true });

        Assert.DoesNotContain(_gitHub.InboxSearches.Last().Queries, q => q.Id == "watched");
        Assert.Contains("Settings", inbox.Sections[2].Detail, StringComparison.Ordinal);
        Assert.Equal("Nothing is waiting for your review.", inbox.Sections[0].Detail);
    }

    [Fact]
    public async Task InboxSettingsKeepSavedViewsInOrderAndRefuseNamelessOrDuplicateOnes()
    {
        InboxSettings saved = await Client.UpdateInboxSettingsAsync(new InboxSettings
        {
            WatchedRepositories = { "acme/billing" },
            SavedViews =
            {
                new SavedInboxView { Name = " Contacts in trouble ", Query = "repo:acme/billing checks:failing,pending contact " },
                new SavedInboxView { Name = "Small and green", Query = "toread:<100 checks:passing" },
            },
        });

        Assert.Equal(["Contacts in trouble", "Small and green"], saved.SavedViews.Select(v => v.Name));
        Assert.Equal("repo:acme/billing checks:failing,pending contact", saved.SavedViews[0].Query);
        InboxSettings read = await Client.GetInboxSettingsAsync(new GetInboxSettingsRequest());
        Assert.Equal(saved, read);

        RpcException nameless = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.UpdateInboxSettingsAsync(new InboxSettings { SavedViews = { new SavedInboxView { Name = " ", Query = "x" } } }));
        Assert.Equal(StatusCode.InvalidArgument, nameless.StatusCode);
        RpcException twice = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.UpdateInboxSettingsAsync(new InboxSettings { SavedViews = { new SavedInboxView { Name = "A" }, new SavedInboxView { Name = "a" } } }));
        Assert.Equal(StatusCode.InvalidArgument, twice.StatusCode);
        Assert.Equal(2, (await Client.GetInboxSettingsAsync(new GetInboxSettingsRequest())).SavedViews.Count);
    }

    [Fact]
    public async Task InboxRejectsBadRepositoriesAndReportsGitHubFailures()
    {
        RpcException bad = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.UpdateInboxSettingsAsync(new InboxSettings { WatchedRepositories = { "not a repo" } }));
        Assert.Equal(StatusCode.InvalidArgument, bad.StatusCode);

        _gitHub.FailWith = new Lumen.GitHub.GitHubAuthenticationException("Run gh auth login.");
        Contracts.Inbox inbox = await Client.ListInboxAsync(new ListInboxRequest { Refresh = true });
        Assert.True(inbox.IsAuthenticationError);
        Assert.Contains("gh auth login", inbox.Error, StringComparison.Ordinal);
        Assert.Equal(3, inbox.Sections.Count);
    }

    [Fact]
    public async Task WatchingTheInboxStreamsTheCurrentStateFirst()
    {
        _gitHub.InboxResults = q => q.Id == "mine" ? [Item("acme/web", 7, "reviewer", DateTimeOffset.UtcNow)] : [];
        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using AsyncServerStreamingCall<Contracts.Inbox> call = Client.WatchInbox(new WatchInboxRequest(), cancellationToken: cts.Token);

        Assert.True(await call.ResponseStream.MoveNext(cts.Token));
        Assert.Single(call.ResponseStream.Current.Sections[1].Items);
    }

    // ---------------------------------------------------------------- M2

    [Fact]
    public async Task DetailsArriveAsEventsAndOnRequestWithLastOpenAsTheBaseline()
    {
        List<PullRequestEvent> events = await CollectUntilAsync(e => e.ChecksUpdated is not null);
        Assert.Contains(events, e => e.TimelineUpdated is not null);
        Assert.Equal("build", events.Last(e => e.ChecksUpdated is not null).ChecksUpdated.Checks.Single().Name);

        Contracts.PullRequestDetails details = await Client.GetPullRequestDetailsAsync(new GetPullRequestDetailsRequest { PullRequest = Pr });
        Assert.Equal("Retries failed invoices.", details.Body);
        Assert.Equal("", details.LastReviewedSha);

        // Reopening (a new analysis) remembers the earlier open as "since last review".
        await CollectUntilAsync(e => e.Complete is not null, refresh: true);
        details = await Client.GetPullRequestDetailsAsync(new GetPullRequestDetailsRequest { PullRequest = Pr });
        Assert.Equal(WorkerScenario.HeadSha, details.LastReviewedSha);
        Assert.True(details.LastReviewedIsOpen);
    }

    [Fact]
    public async Task IssueCommentIsPostedAndJoinsTheTimeline()
    {
        await CollectUntilAsync(e => e.TimelineUpdated is not null);

        Contracts.TimelineItem item = await Client.PostIssueCommentAsync(new PostIssueCommentRequest { PullRequest = Pr, Body = "  Thanks!  " });

        Assert.Equal("Thanks!", item.Body);
        List<PullRequestEvent> replay = await CollectUntilAsync(e => e.TimelineUpdated?.Timeline.Any(t => t.Body == "Thanks!") == true, refresh: false);
        Assert.NotNull(replay.Last().TimelineUpdated);
    }

    [Fact]
    public async Task NewHeadIsAnnounced()
    {
        await CollectUntilAsync(e => e.ChecksUpdated is not null);
        string newHead = new string('3', 40);
        _gitHub.Details = key => new Domain.PullRequestDetails { Key = key, Title = "t", Author = "sarah-chen", HeadSha = newHead };

        List<PullRequestEvent> events = await CollectUntilAsync(e => e.HeadChanged is not null, refresh: false);

        Assert.Equal(new HeadChanged { OldSha = WorkerScenario.HeadSha, NewSha = newHead }, events.Last().HeadChanged);
    }

    // ---------------------------------------------------------------- M3–M5

    [Fact]
    public async Task PendingCommentsStartOneReviewAndSubmitApproves()
    {
        await CollectUntilAsync(e => e.Complete is not null);

        Contracts.PendingReview pending = await Client.AddPendingCommentAsync(new AddPendingCommentRequest
        {
            PullRequest = Pr,
            Path = WorkerScenario.NewWorkerPath,
            Line = 7,
            StartLine = 5,
            Body = "Range comment",
        });
        pending = await Client.AddPendingCommentAsync(new AddPendingCommentRequest
        {
            PullRequest = Pr,
            Path = WorkerScenario.NewWorkerPath,
            Line = 9,
            Body = "Single-line comment",
        });

        Assert.Equal(2, pending.Comments.Count);
        Assert.Equal(5, pending.Comments[0].StartLine);
        Assert.Equal(9, pending.Comments[1].Line);
        Assert.Empty(_gitHub.Posted);

        Contracts.PendingReview edited = await Client.UpdatePendingCommentAsync(new UpdatePendingCommentRequest { PullRequest = Pr, CommentId = pending.Comments[0].Id, Body = "Edited" });
        Assert.Equal("Edited", edited.Comments[0].Body);
        Contracts.PendingReview deleted = await Client.DeletePendingCommentAsync(new DeletePendingCommentRequest { PullRequest = Pr, CommentId = pending.Comments[0].Id });
        Assert.Single(deleted.Comments);

        SubmitReviewReply reply = await Client.SubmitReviewAsync(new SubmitReviewRequest { PullRequest = Pr, Event = Contracts.ReviewEvent.Approve, Body = "LGTM" });

        Assert.Equal(WorkerScenario.HeadSha, reply.HeadSha);
        (string ReviewId, Domain.ReviewEvent Event, string Body) submitted = Assert.Single(_gitHub.Submitted);
        Assert.Equal((Domain.ReviewEvent.Approve, "LGTM"), (submitted.Event, submitted.Body));
        Assert.Equal("", (await Client.GetPendingReviewAsync(new GetPendingReviewRequest { PullRequest = Pr })).Id);

        // The review becomes the "since last review" baseline.
        Contracts.PullRequestDetails details = await Client.GetPullRequestDetailsAsync(new GetPullRequestDetailsRequest { PullRequest = Pr });
        Assert.Equal((WorkerScenario.HeadSha, false), (details.LastReviewedSha, details.LastReviewedIsOpen));
    }

    [Fact]
    public async Task PostNowGoesIntoAnExistingPendingReviewAndSaysSo()
    {
        await CollectUntilAsync(e => e.Complete is not null);
        _gitHub.Pending = new Domain.PendingReview { Id = "PRR_web" };

        PostReviewCommentReply reply = await Client.PostReviewCommentAsync(new PostReviewCommentRequest
        {
            PullRequest = Pr,
            Path = WorkerScenario.NewWorkerPath,
            Line = 3,
            Body = "Now please",
        });

        Assert.True(reply.AddedToPendingReview);
        Assert.Equal("PRR_web", reply.PendingReview.Id);
        Assert.Single(reply.PendingReview.Comments);
        Assert.Empty(_gitHub.Posted);
    }

    [Fact]
    public async Task PostNowOnTheBaseSideOfARange()
    {
        await CollectUntilAsync(e => e.Complete is not null);

        PostReviewCommentReply reply = await Client.PostReviewCommentAsync(new PostReviewCommentRequest
        {
            PullRequest = Pr,
            Path = WorkerScenario.NewWorkerPath,
            Line = 4,
            StartLine = 2,
            Body = "Range",
        });

        Assert.False(reply.AddedToPendingReview);
        NewReviewComment posted = Assert.Single(_gitHub.Posted);
        Assert.Equal((2, 4, Domain.DiffSide.Right), (posted.StartLine, posted.Line, posted.Side));

        // Deleted lines comment on the base side; the scenario's file is new, so there are none.
        RpcException ex = await Assert.ThrowsAsync<RpcException>(async () => await Client.PostReviewCommentAsync(new PostReviewCommentRequest
        {
            PullRequest = Pr,
            Path = WorkerScenario.NewWorkerPath,
            Line = 4,
            Side = Contracts.DiffSide.Left,
            Body = "Base side",
        }));
        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);
    }

    [Fact]
    public async Task ThreadsStreamAndCanBeRepliedToAndResolved()
    {
        _gitHub.Threads.Add(new Domain.ReviewThread
        {
            Id = "T_x",
            Path = WorkerScenario.NewWorkerPath,
            Line = 5,
            OriginalLine = 5,
            CanResolve = true,
            Comments = [new Domain.ThreadComment { Id = "C_x", Author = "sam", Body = "Why?", CreatedAt = DateTimeOffset.UtcNow }],
        });

        List<PullRequestEvent> events = await CollectUntilAsync(e => e.Complete is not null);
        RepeatedField<Contracts.ReviewThread> threads = events.First(e => e.ThreadsUpdated is not null).ThreadsUpdated.Threads;
        Assert.Equal("Why?", Assert.Single(threads).Comments.Single().Body);

        Contracts.ReviewThread replied = await Client.ReplyToThreadAsync(new ReplyToThreadRequest { PullRequest = Pr, ThreadId = "T_x", Body = "Because." });
        Assert.Equal(["Why?", "Because."], replied.Comments.Select(c => c.Body));
        Assert.False(replied.Comments[1].IsPending);

        Contracts.ReviewThread resolved = await Client.SetThreadResolvedAsync(new SetThreadResolvedRequest { PullRequest = Pr, ThreadId = "T_x", Resolved = true });
        Assert.True(resolved.IsResolved);
        Assert.True(_gitHub.Threads.Single().IsResolved);

        RpcException missing = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.SetThreadResolvedAsync(new SetThreadResolvedRequest { PullRequest = Pr, ThreadId = "nope", Resolved = true }));
        Assert.Equal(StatusCode.NotFound, missing.StatusCode);
    }

    [Fact]
    public async Task AuthorsCannotApproveTheirOwnPullRequest()
    {
        _gitHub.Author = "reviewer";
        await CollectUntilAsync(e => e.Complete is not null);

        RpcException ex = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.SubmitReviewAsync(new SubmitReviewRequest { PullRequest = Pr, Event = Contracts.ReviewEvent.Approve }));
        Assert.Equal(StatusCode.InvalidArgument, ex.StatusCode);

        RpcException empty = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.SubmitReviewAsync(new SubmitReviewRequest { PullRequest = Pr, Event = Contracts.ReviewEvent.Comment }));
        Assert.Equal(StatusCode.InvalidArgument, empty.StatusCode);
        Assert.Empty(_gitHub.Submitted);

        await Client.SubmitReviewAsync(new SubmitReviewRequest { PullRequest = Pr, Event = Contracts.ReviewEvent.Comment, Body = "Notes to self" });
        Assert.Single(_gitHub.Submitted);
    }

    // ---------------------------------------------------------------- Feedback view

    [Fact]
    public async Task RequestingReviewersReturnsThemAsRequested()
    {
        await CollectUntilAsync(e => e.Complete is not null);

        RequestReviewersReply reply = await Client.RequestReviewersAsync(new RequestReviewersRequest { PullRequest = Pr, Logins = { "mona", " @hubot " } });

        Assert.Equal(["mona", "hubot"], _gitHub.RequestedReviewers);
        Assert.Equal(["mona", "hubot"], reply.Reviewers.Select(r => r.Login));
        Assert.All(reply.Reviewers, r => Assert.True(r.IsRequested));
    }

    [Fact]
    public async Task ARefusedReviewerRequestBecomesPermissionDeniedOrFailedPrecondition()
    {
        await CollectUntilAsync(e => e.Complete is not null);

        _gitHub.FailRequestReviewersWith = new GitHub.GitHubApiException(System.Net.HttpStatusCode.Forbidden, "403", "Must have push access.");
        RpcException forbidden = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.RequestReviewersAsync(new RequestReviewersRequest { PullRequest = Pr, Logins = { "mona" } }));
        Assert.Equal(StatusCode.PermissionDenied, forbidden.StatusCode);

        _gitHub.FailRequestReviewersWith = new GitHub.GitHubApiException(System.Net.HttpStatusCode.NotFound, "404", "Not Found");
        RpcException hidden = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.RequestReviewersAsync(new RequestReviewersRequest { PullRequest = Pr, Logins = { "mona" } }));
        Assert.Equal(StatusCode.PermissionDenied, hidden.StatusCode);

        _gitHub.FailRequestReviewersWith = new GitHub.GitHubApiException(
            System.Net.HttpStatusCode.UnprocessableEntity, "422", "Reviews may only be requested from collaborators.");
        RpcException refused = await Assert.ThrowsAsync<RpcException>(async () =>
            await Client.RequestReviewersAsync(new RequestReviewersRequest { PullRequest = Pr, Logins = { "stranger" } }));
        Assert.Equal(StatusCode.FailedPrecondition, refused.StatusCode);
        Assert.Equal("Reviews may only be requested from collaborators.", refused.Status.Detail);
    }

    [Fact]
    public async Task SubmittingResolvesThreadsAndThenRequestsReviewers()
    {
        _gitHub.Threads.Add(new Domain.ReviewThread
        {
            Id = "T_x",
            Path = WorkerScenario.NewWorkerPath,
            Line = 5,
            OriginalLine = 5,
            CanResolve = true,
            Comments = [new Domain.ThreadComment { Id = "C_x", Author = "sam", Body = "Why?", CreatedAt = DateTimeOffset.UtcNow }],
        });
        await CollectUntilAsync(e => e.Complete is not null);

        SubmitReviewReply reply = await Client.SubmitReviewAsync(new SubmitReviewRequest
        {
            PullRequest = Pr,
            Event = Contracts.ReviewEvent.Comment,
            Body = "Addressed.",
            ResolveThreadIds = { "T_x" },
            RequestReviewers = { "sam" },
        });

        Assert.Equal("", reply.FollowUpError);
        Assert.Single(_gitHub.Submitted);
        Assert.True(_gitHub.Threads.Single().IsResolved);
        Assert.Equal(["sam"], _gitHub.RequestedReviewers);
        Contracts.PullRequestDetails details = await Client.GetPullRequestDetailsAsync(new GetPullRequestDetailsRequest { PullRequest = Pr });
        Assert.True(details.Reviewers.Single(r => r.Login == "sam").IsRequested);
    }

    [Fact]
    public async Task AFailedFollowUpComesBackWithTheReviewStillPosted()
    {
        _gitHub.Author = "reviewer";
        await CollectUntilAsync(e => e.Complete is not null);
        _gitHub.FailRequestReviewersWith = new GitHub.GitHubApiException(
            System.Net.HttpStatusCode.UnprocessableEntity, "422", "Reviews may only be requested from collaborators.");

        // The author answering feedback: a comment review on their own pull request is allowed.
        SubmitReviewReply reply = await Client.SubmitReviewAsync(new SubmitReviewRequest
        {
            PullRequest = Pr,
            Event = Contracts.ReviewEvent.Comment,
            Body = "Fixed, have another look.",
            ResolveThreadIds = { "T_gone" },
            RequestReviewers = { "stranger" },
        });

        Assert.Single(_gitHub.Submitted);
        Assert.NotEqual("", reply.Url);
        Assert.Contains("Couldn't resolve a thread", reply.FollowUpError, StringComparison.Ordinal);
        Assert.Contains("Reviews may only be requested from collaborators.", reply.FollowUpError, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ThreadChangesAreEmptyWhenThereAreNoThreads()
    {
        await CollectUntilAsync(e => e.Complete is not null);

        ThreadChanges changes = await Client.GetThreadChangesAsync(new GetThreadChangesRequest { PullRequest = Pr });

        Assert.Equal(WorkerScenario.HeadSha, changes.HeadSha);
        Assert.Empty(changes.Changes);
    }

    private async Task<List<PullRequestEvent>> CollectUntilAsync(Func<PullRequestEvent, bool> stop, bool refresh = false)
    {
        using CancellationTokenSource cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using AsyncServerStreamingCall<PullRequestEvent> call = Client.WatchPullRequest(new WatchPullRequestRequest { PullRequest = Pr, Refresh = refresh }, cancellationToken: cts.Token);
        List<PullRequestEvent> events = new List<PullRequestEvent>();
        bool seenComplete = false, matched = false;
        await foreach (PullRequestEvent evt in call.ResponseStream.ReadAllAsync(cts.Token))
        {
            events.Add(evt);
            seenComplete |= evt.Complete is not null || evt.Failed is not null;
            matched |= stop(evt);
            if (matched && seenComplete)
            {
                break;
            }
        }

        return events;
    }
}
