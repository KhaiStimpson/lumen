using System.Runtime.CompilerServices;
using Grpc.Core;
using Grpc.Net.Client;
using Lumen.Contracts;

namespace Lumen.App.Services;

/// <summary>Talks to the local engine over gRPC; restarts it transparently if it goes away mid-review.</summary>
public sealed class EngineReviewSource : IReviewSource
{
    private readonly EngineLauncher _launcher;
    private readonly SemaphoreSlim _connectGate = new(1, 1);
    private GrpcChannel? _channel;
    private int _processId;

    public EngineReviewSource(EngineLauncher launcher)
    {
        _launcher = launcher;
    }

    public string Description => _processId == 0 ? "Local engine" : $"Local engine · pid {_processId}";

    public IAsyncEnumerable<PullRequestEvent> WatchAsync(PullRequestRef pullRequest, bool refresh, CancellationToken cancellationToken) =>
        WatchAsync(new WatchPullRequestRequest { PullRequest = pullRequest, Refresh = refresh }, cancellationToken);

    public async IAsyncEnumerable<PullRequestEvent> WatchAsync(
        WatchPullRequestRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        for (int attempt = 0; ; attempt++)
        {
            ReviewEngine.ReviewEngineClient client = await ClientAsync(cancellationToken).ConfigureAwait(false);
            WatchPullRequestRequest attemptRequest = request.Clone();
            attemptRequest.Refresh = request.Refresh || attempt > 0;
            using AsyncServerStreamingCall<PullRequestEvent> call = client.WatchPullRequest(attemptRequest, cancellationToken: cancellationToken);

            IAsyncEnumerator<PullRequestEvent> enumerator = call.ResponseStream.ReadAllAsync(cancellationToken).GetAsyncEnumerator(cancellationToken);
            bool lost = false;
            await using (enumerator.ConfigureAwait(false))
            {
                while (true)
                {
                    try
                    {
                        if (!await enumerator.MoveNextAsync().ConfigureAwait(false))
                        {
                            yield break;
                        }
                    }
                    catch (RpcException ex) when (ex.StatusCode is StatusCode.Unavailable or StatusCode.Internal && attempt < 2)
                    {
                        // The engine died (or was restarted). Reconnect — the launcher starts a fresh one — and resubscribe.
                        await ResetAsync().ConfigureAwait(false);
                        lost = true;
                        break;
                    }

                    yield return enumerator.Current;
                }
            }

            if (!lost)
            {
                yield break;
            }
        }
    }

    public async Task<FileDiff> GetFileDiffAsync(GetFileDiffRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetFileDiffAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task PreparePullRequestAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .PreparePullRequestAsync(new PreparePullRequestRequest { PullRequest = pullRequest }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<SourceFile> GetSourceFileAsync(PullRequestRef pullRequest, string path, CancellationToken cancellationToken, bool fromBase = false) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetSourceFileAsync(new GetSourceFileRequest { PullRequest = pullRequest, Path = path, FromBase = fromBase }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<PostReviewCommentReply> PostCommentAsync(PostReviewCommentRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .PostReviewCommentAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task SetFileViewedAsync(PullRequestRef pullRequest, string path, bool viewed, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .SetFileViewedAsync(
                new SetFileViewedRequest { PullRequest = pullRequest, Path = path, Viewed = viewed },
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<ReviewSettingsReply> GetReviewSettingsAsync(ReviewSettingsRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetReviewSettingsAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<ReviewSettingsReply> UpdateReviewSettingsAsync(UpdateReviewSettingsRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .UpdateReviewSettingsAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<Inbox> ListInboxAsync(bool refresh, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .ListInboxAsync(new ListInboxRequest { Refresh = refresh }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async IAsyncEnumerable<Inbox> WatchInboxAsync([EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ReviewEngine.ReviewEngineClient client = await ClientAsync(cancellationToken).ConfigureAwait(false);
        using AsyncServerStreamingCall<Inbox> call = client.WatchInbox(new WatchInboxRequest(), cancellationToken: cancellationToken);
        await foreach (Inbox inbox in call.ResponseStream.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return inbox;
        }
    }

    public async Task<InboxSettings> GetInboxSettingsAsync(CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetInboxSettingsAsync(new GetInboxSettingsRequest(), cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<InboxSettings> UpdateInboxSettingsAsync(InboxSettings settings, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .UpdateInboxSettingsAsync(settings, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<PullRequestDetails> GetPullRequestDetailsAsync(PullRequestRef pullRequest, bool refresh, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetPullRequestDetailsAsync(new GetPullRequestDetailsRequest { PullRequest = pullRequest, Refresh = refresh }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<DiffRange> GetDiffRangeAsync(GetDiffRangeRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetDiffRangeAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<TimelineItem> PostIssueCommentAsync(PullRequestRef pullRequest, string body, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .PostIssueCommentAsync(new PostIssueCommentRequest { PullRequest = pullRequest, Body = body }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<ReviewThread> ReplyToThreadAsync(PullRequestRef pullRequest, string threadId, string body, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .ReplyToThreadAsync(new ReplyToThreadRequest { PullRequest = pullRequest, ThreadId = threadId, Body = body }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<ReviewThread> SetThreadResolvedAsync(PullRequestRef pullRequest, string threadId, bool resolved, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .SetThreadResolvedAsync(new SetThreadResolvedRequest { PullRequest = pullRequest, ThreadId = threadId, Resolved = resolved }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<PendingReview> GetPendingReviewAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetPendingReviewAsync(new GetPendingReviewRequest { PullRequest = pullRequest }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<PendingReview> AddPendingCommentAsync(AddPendingCommentRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .AddPendingCommentAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<PendingReview> UpdatePendingCommentAsync(PullRequestRef pullRequest, string commentId, string body, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .UpdatePendingCommentAsync(new UpdatePendingCommentRequest { PullRequest = pullRequest, CommentId = commentId, Body = body }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<PendingReview> DeletePendingCommentAsync(PullRequestRef pullRequest, string commentId, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .DeletePendingCommentAsync(new DeletePendingCommentRequest { PullRequest = pullRequest, CommentId = commentId }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<SubmitReviewReply> SubmitReviewAsync(SubmitReviewRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .SubmitReviewAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<ThreadChanges> GetThreadChangesAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetThreadChangesAsync(new GetThreadChangesRequest { PullRequest = pullRequest }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<RequestReviewersReply> RequestReviewersAsync(PullRequestRef pullRequest, IReadOnlyList<string> logins, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .RequestReviewersAsync(new RequestReviewersRequest { PullRequest = pullRequest, Logins = { logins } }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<LocalBranches> ListLocalBranchesAsync(CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .ListLocalBranchesAsync(new ListLocalBranchesRequest(), cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<MarksUpdated> SetMarkedAsync(SetMarkedRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .SetMarkedAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<SinceLastLook> GetSinceLastLookAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetSinceLastLookAsync(new GetSinceLastLookRequest { PullRequest = pullRequest }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<SlicingReportReply> GetSlicingReportAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetSlicingReportAsync(new GetSlicingReportRequest { PullRequest = pullRequest }, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<FileSymbols> GetFileSymbolsAsync(FileSymbolsRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetFileSymbolsAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<SymbolDefinitions> GetDefinitionAsync(SymbolAtRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetDefinitionAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<SymbolHover> GetHoverAsync(SymbolAtRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetHoverAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async IAsyncEnumerable<UsagesUpdate> FindUsagesAsync(FindUsagesRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // Disposing the call (the caller stops reading or cancels) cancels the search in the engine.
        ReviewEngine.ReviewEngineClient client = await ClientAsync(cancellationToken).ConfigureAwait(false);
        using AsyncServerStreamingCall<UsagesUpdate> call = client.FindUsages(request, cancellationToken: cancellationToken);
        await foreach (UsagesUpdate update in call.ResponseStream.ReadAllAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return update;
        }
    }

    public async Task<SymbolSearchResults> SearchSymbolsAsync(SearchSymbolsRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .SearchSymbolsAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    public async Task<MemberLenses> GetMemberLensesAsync(MemberLensesRequest request, CancellationToken cancellationToken) =>
        await (await ClientAsync(cancellationToken).ConfigureAwait(false))
            .GetMemberLensesAsync(request, cancellationToken: cancellationToken)
            .ConfigureAwait(false);

    private async Task<ReviewEngine.ReviewEngineClient> ClientAsync(CancellationToken cancellationToken)
    {
        await _connectGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_channel is null)
            {
                (_channel, _processId) = await _launcher.ConnectAsync(cancellationToken).ConfigureAwait(false);
            }

            return new ReviewEngine.ReviewEngineClient(_channel);
        }
        finally
        {
            _connectGate.Release();
        }
    }

    private async Task ResetAsync()
    {
        await _connectGate.WaitAsync().ConfigureAwait(false);
        try
        {
            _channel?.Dispose();
            _channel = null;
            _processId = 0;
        }
        finally
        {
            _connectGate.Release();
        }
    }

    public ValueTask DisposeAsync()
    {
        _channel?.Dispose();
        _connectGate.Dispose();
        return ValueTask.CompletedTask;
    }
}
