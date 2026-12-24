using System.Reflection;
using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain;
using Lumen.Engine.Mapping;
using Lumen.Engine.Sessions;
using Lumen.GitHub;
using Lumen.Triage;

namespace Lumen.Engine.Services;

public sealed partial class ReviewEngineService(
    PullRequestSessionManager sessions,
    IGitHubClient gitHub,
    ReviewSettingsStore reviewSettings,
    Inbox.InboxService inbox,
    ReviewActions actions,
    IPullRequestVisitStore visits,
    Review.Tracking tracking,
    Review.ReviewProgressReader progress,
    ILocalRepositories localRepositories,
    PullRequestPrefetcher prefetcher,
    TimeProvider time) : ReviewEngine.ReviewEngineBase
{
    private static readonly string Version =
        typeof(ReviewEngineService).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";

    public override Task<PingReply> Ping(PingRequest request, ServerCallContext context) =>
        Task.FromResult(new PingReply { Version = Version, ProcessId = Environment.ProcessId });

    public override async Task WatchPullRequest(
        WatchPullRequestRequest request,
        IServerStreamWriter<PullRequestEvent> responseStream,
        ServerCallContext context)
    {
        PullRequestSession session;
        if (request.Local is { ClonePath.Length: > 0 } local)
        {
            try
            {
                if (local.BaseRef.Length == 0)
                {
                    local = local.Clone();
                    local.BaseRef = await localRepositories.DefaultBaseAsync(local.ClonePath, context.CancellationToken).ConfigureAwait(false);
                }

                session = sessions.GetOrStart(ProtoMapper.FromProto(local), request.Refresh);
            }
            catch (ArgumentException ex)
            {
                throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
            }
        }
        else
        {
            session = sessions.GetOrStart(ProtoMapper.ToKey(request.PullRequest), request.Refresh);
        }

        await foreach (PullRequestEvent evt in session.SubscribeAsync(context.CancellationToken).ConfigureAwait(false))
        {
            await responseStream.WriteAsync(evt, context.CancellationToken).ConfigureAwait(false);
        }
    }

    public override Task<PreparePullRequestReply> PreparePullRequest(PreparePullRequestRequest request, ServerCallContext context)
    {
        if (request.PullRequest is { Owner.Length: > 0, Name.Length: > 0, Number: > 0 } pullRequest)
        {
            PullRequestKey key = ProtoMapper.ToKey(pullRequest);
            if (sessions.Find(key) is null)
            {
                prefetcher.Prepare(key);
            }
        }

        return Task.FromResult(new PreparePullRequestReply());
    }

    public override async Task<FileDiff> GetFileDiff(GetFileDiffRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequireSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.PullRequestSnapshot snapshot = session.Snapshot
            ?? throw new RpcException(new Status(StatusCode.FailedPrecondition, "Pull request is still loading."));

        if (request.Range is { FromSha.Length: > 0, ToSha.Length: > 0 } range)
        {
            DiffRangeResult result = await RunAsync(() => actions.GetRangeAsync(session, range.FromSha, range.ToSha, request.IgnoreWhitespace, context.CancellationToken)).ConfigureAwait(false);
            ChangedFile inRange = result.Files.FirstOrDefault(f => f.Path == request.Path)
                ?? throw new RpcException(new Status(StatusCode.NotFound, $"'{request.Path}' didn't change in that range."));
            return ProtoMapper.ToProto(inRange);
        }

        ChangedFile file = snapshot.FindFile(request.Path)
            ?? throw new RpcException(new Status(StatusCode.NotFound, $"'{request.Path}' is not part of this pull request."));
        if (request.IgnoreWhitespace)
        {
            ChangedFile? insensitive = await RunAsync(() => actions.GetWhitespaceInsensitiveFileAsync(session, request.Path, context.CancellationToken)).ConfigureAwait(false);
            return ProtoMapper.ToProto(insensitive ?? file);
        }

        return ProtoMapper.ToProto(file);
    }

    public override async Task<SourceFile> GetSourceFile(GetSourceFileRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequireSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        IPullRequestCheckout checkout = session.Checkout
            ?? throw new RpcException(new Status(StatusCode.FailedPrecondition, "Pull request is still loading."));
        try
        {
            string basePath = session.Snapshot?.FindFile(request.Path)?.OldPath ?? request.Path;
            string? text = request.FromBase
                ? await checkout.ReadBaseFileAsync(basePath, context.CancellationToken).ConfigureAwait(false)
                : await checkout.ReadHeadFileAsync(request.Path, context.CancellationToken).ConfigureAwait(false);
            return new SourceFile { Path = request.Path, Text = text ?? "", Exists = text is not null };
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    public override async Task<PostReviewCommentReply> PostReviewComment(PostReviewCommentRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.PullRequestSnapshot snapshot = session.Snapshot
            ?? throw new RpcException(new Status(StatusCode.FailedPrecondition, "Pull request is still loading."));

        if (string.IsNullOrWhiteSpace(request.Body))
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Comment body is empty."));
        }

        NewReviewComment comment = NewComment(session.Key, snapshot.HeadSha, request.Path, request.Line, request.Body, request.Side, request.StartLine, request.StartSide);
        (PostedComment? posted, Domain.PendingReview? pending) = await RunAsync(() => actions.PostNowAsync(session, comment, context.CancellationToken)).ConfigureAwait(false);

        return posted is not null
            ? new PostReviewCommentReply { CommentId = posted.Id, Url = posted.Url }
            : new PostReviewCommentReply { AddedToPendingReview = true, PendingReview = ProtoMapper.ToProto(pending) };
    }

    public override async Task<SetFileViewedReply> SetFileViewed(SetFileViewedRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.PullRequestSnapshot snapshot = session.Snapshot
            ?? throw new RpcException(new Status(StatusCode.FailedPrecondition, "Pull request is still loading."));
        if (snapshot.FindFile(request.Path) is null)
        {
            throw new RpcException(new Status(StatusCode.NotFound, $"'{request.Path}' is not part of this pull request."));
        }

        try
        {
            await gitHub.SetFileViewedAsync(session.Key, request.Path, request.Viewed, context.CancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is GitHubApiException or GitHubAuthenticationException or HttpRequestException)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, $"GitHub didn't save it: {ex.Message}"));
        }

        // Published so a client that re-attaches replays the tick rather than the snapshot's original state.
        session.Publish(new PullRequestEvent { FileViewed = new FileViewed { Path = request.Path, Viewed = request.Viewed } });
        return new SetFileViewedReply();
    }

    public override Task<ReviewSettingsReply> GetReviewSettings(ReviewSettingsRequest request, ServerCallContext context)
    {
        try
        {
            return Task.FromResult(ReviewSettingsReply(RepositoryOf(request.Owner, request.Name)));
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
    }

    public override Task<ReviewSettingsReply> UpdateReviewSettings(UpdateReviewSettingsRequest request, ServerCallContext context)
    {
        RepositoryRef? repository = RepositoryOf(request.Owner, request.Name);
        ReviewRules rules = request.Rules ?? new ReviewRules();
        try
        {
            if (repository is null)
            {
                reviewSettings.UpdateGlobal(new Lumen.Triage.ReviewSettings
                {
                    MechanicalPaths = [.. rules.MechanicalPaths],
                    SkippedPaths = [.. rules.SkippedPaths],
                });
            }
            else
            {
                reviewSettings.Update(repository, new RepositoryReviewSettings
                {
                    MechanicalPaths = [.. rules.MechanicalPaths],
                    SkippedPaths = [.. rules.SkippedPaths],
                });
            }
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, $"Could not save settings: {ex.Message}"));
        }

        return Task.FromResult(ReviewSettingsReply(repository));
    }

    private ReviewSettingsReply ReviewSettingsReply(RepositoryRef? repository)
    {
        ReviewSettings global = reviewSettings.Global;
        ReviewSettingsReply reply = new()
        {
            Global = ToProto(global.MechanicalPaths, global.SkippedPaths),
            SettingsPath = reviewSettings.SettingsPath,
        };
        reply.BuiltInMechanicalPaths.AddRange(Lumen.Triage.MechanicalClassifier.BuiltInDescriptions);

        if (repository is not null)
        {
            RepositoryReviewSettings own = reviewSettings.Get(repository);
            reply.Repository = ToProto(own.MechanicalPaths, own.SkippedPaths);
            reply.RepositorySettingsPath = reviewSettings.PathFor(repository);
        }

        return reply;
    }

    private static RepositoryRef? RepositoryOf(string owner, string name)
    {
        if (owner.Length == 0 && name.Length == 0)
        {
            return null;
        }

        if (owner.Length == 0 || name.Length == 0)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Give both the repository owner and name, or neither."));
        }

        return new RepositoryRef(owner, name);
    }

    private static ReviewRules ToProto(IEnumerable<string> mechanicalPaths, IEnumerable<string> skippedPaths)
    {
        ReviewRules rules = new();
        rules.MechanicalPaths.AddRange(mechanicalPaths);
        rules.SkippedPaths.AddRange(skippedPaths);
        return rules;
    }

    // Inbox

    public override Task<Contracts.Inbox> ListInbox(ListInboxRequest request, ServerCallContext context) =>
        inbox.GetAsync(request.Refresh, context.CancellationToken);

    public override async Task WatchInbox(WatchInboxRequest request, IServerStreamWriter<Contracts.Inbox> responseStream, ServerCallContext context)
    {
        await foreach (Contracts.Inbox update in inbox.WatchAsync(context.CancellationToken).ConfigureAwait(false))
        {
            await responseStream.WriteAsync(update, context.CancellationToken).ConfigureAwait(false);
        }
    }

    public override Task<InboxSettings> GetInboxSettings(GetInboxSettingsRequest request, ServerCallContext context) =>
        Task.FromResult(inbox.GetSettings());

    public override Task<InboxSettings> UpdateInboxSettings(InboxSettings request, ServerCallContext context)
    {
        try
        {
            return Task.FromResult(inbox.UpdateSettings(request));
        }
        catch (ArgumentException ex)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, ex.Message));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RpcException(new Status(StatusCode.Unavailable, $"Could not save settings: {ex.Message}"));
        }
    }

    // Context

    public override async Task<Contracts.PullRequestDetails> GetPullRequestDetails(GetPullRequestDetailsRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        if (request.Refresh || session.Details is null)
        {
            await sessions.RefreshDetailsAsync(session, context.CancellationToken).ConfigureAwait(false);
        }

        Domain.PullRequestDetails details = session.Details
            ?? throw new RpcException(new Status(StatusCode.Unavailable, "Couldn't read the conversation from GitHub."));
        (string? lastReviewed, bool isOpen) = await actions.LastReviewedAsync(session, context.CancellationToken).ConfigureAwait(false);
        return ProtoMapper.ToProto(details, lastReviewed, isOpen);
    }

    public override async Task<Contracts.DiffRange> GetDiffRange(GetDiffRangeRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequireSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        if (request.Range is not { FromSha.Length: > 0, ToSha.Length: > 0 } range)
        {
            throw new RpcException(new Status(StatusCode.InvalidArgument, "Give both ends of the range."));
        }

        DiffRangeResult result = await RunAsync(() => actions.GetRangeAsync(session, range.FromSha, range.ToSha, request.IgnoreWhitespace, context.CancellationToken)).ConfigureAwait(false);
        DiffRange reply = new() { Range = range, IsForcePush = result.IsForcePush, Note = result.Note ?? "" };
        reply.Files.AddRange(result.Files.Select(f => ProtoMapper.ToSummary(f, false)));
        return reply;
    }

    public override async Task<Contracts.TimelineItem> PostIssueComment(PostIssueCommentRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.TimelineItem item = await RunAsync(() => actions.PostIssueCommentAsync(session, request.Body, context.CancellationToken)).ConfigureAwait(false);
        return ProtoMapper.ToProto(item);
    }

    // Threads

    public override async Task<Contracts.ReviewThread> ReplyToThread(ReplyToThreadRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.ReviewThread thread = await RunAsync(() => actions.ReplyAsync(session, request.ThreadId, request.Body, context.CancellationToken)).ConfigureAwait(false);
        return ProtoMapper.ToProto(thread);
    }

    public override async Task<Contracts.ReviewThread> SetThreadResolved(SetThreadResolvedRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.ReviewThread thread = await RunAsync(() => actions.SetResolvedAsync(session, request.ThreadId, request.Resolved, context.CancellationToken)).ConfigureAwait(false);
        return ProtoMapper.ToProto(thread);
    }

    // Pending review

    public override async Task<Contracts.PendingReview> GetPendingReview(GetPendingReviewRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        await sessions.RefreshReviewStateAsync(session, context.CancellationToken).ConfigureAwait(false);
        return ProtoMapper.ToProto(session.PendingReview);
    }

    public override async Task<Contracts.PendingReview> AddPendingComment(AddPendingCommentRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.PullRequestSnapshot snapshot = session.Snapshot
            ?? throw new RpcException(new Status(StatusCode.FailedPrecondition, "Pull request is still loading."));
        NewReviewComment comment = NewComment(session.Key, snapshot.HeadSha, request.Path, request.Line, request.Body, request.Side, request.StartLine, request.StartSide);
        Domain.PendingReview pending = await RunAsync(() => actions.AddPendingAsync(
            session, comment, NullIfEmpty(request.ReplyToThreadId), context.CancellationToken)).ConfigureAwait(false);
        return ProtoMapper.ToProto(pending);
    }

    public override async Task<Contracts.PendingReview> UpdatePendingComment(UpdatePendingCommentRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.PendingReview? pending = await RunAsync(() => actions.UpdatePendingAsync(session, request.CommentId, request.Body, context.CancellationToken)).ConfigureAwait(false);
        return ProtoMapper.ToProto(pending);
    }

    public override async Task<Contracts.PendingReview> DeletePendingComment(DeletePendingCommentRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.PendingReview? pending = await RunAsync(() => actions.DeletePendingAsync(session, request.CommentId, context.CancellationToken)).ConfigureAwait(false);
        return ProtoMapper.ToProto(pending);
    }

    public override async Task<SubmitReviewReply> SubmitReview(SubmitReviewRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        Domain.ReviewEvent reviewEvent = request.Event switch
        {
            Contracts.ReviewEvent.Approve => Domain.ReviewEvent.Approve,
            Contracts.ReviewEvent.RequestChanges => Domain.ReviewEvent.RequestChanges,
            _ => Domain.ReviewEvent.Comment,
        };
        (SubmittedReview? review, string? head, string? followUpError) = await RunAsync(() => actions.SubmitAsync(
            session,
            reviewEvent,
            request.Body,
            context.CancellationToken,
            [.. request.ResolveThreadIds],
            [.. request.RequestReviewers])).ConfigureAwait(false);
        return new SubmitReviewReply { Url = review.Url, HeadSha = head, FollowUpError = followUpError ?? "" };
    }

    // Feedback view

    /// <summary>A local branch has no review threads, so it has no changes to report.</summary>
    public override async Task<ThreadChanges> GetThreadChanges(GetThreadChangesRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequireSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        (string head, IReadOnlyList<Sessions.ThreadChange> changes) = await RunAsync(() => actions.GetThreadChangesAsync(session, context.CancellationToken)).ConfigureAwait(false);
        return ProtoMapper.ToProto(head, changes);
    }

    public override async Task<RequestReviewersReply> RequestReviewers(RequestReviewersRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequirePostableSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        IReadOnlyList<PullRequestReviewer> reviewers = await RunAsync(() => actions.RequestReviewersAsync(session, [.. request.Logins], context.CancellationToken)).ConfigureAwait(false);
        RequestReviewersReply reply = new();
        reply.Reviewers.AddRange(reviewers.Select(ProtoMapper.ToProto));
        return reply;
    }

    private static NewReviewComment NewComment(
        PullRequestKey key,
        string headSha,
        string path,
        int line,
        string body,
        Contracts.DiffSide side,
        int startLine,
        Contracts.DiffSide startSide) =>
        new(
            key,
            headSha,
            path,
            line,
            body,
            ProtoMapper.FromProto(side),
            startLine > 0 && startLine != line ? startLine : null,
            startLine > 0 && startLine != line ? ProtoMapper.FromProto(startSide) : null);

    private static string? NullIfEmpty(string value) => string.IsNullOrEmpty(value) ? null : value;

    /// <summary>Turns a refused review action into the matching RPC status.</summary>
    private static async Task<T> RunAsync<T>(Func<Task<T>> action)
    {
        try
        {
            return await action().ConfigureAwait(false);
        }
        catch (ReviewActionException ex)
        {
            throw new RpcException(new Status(
                ex.Error switch
                {
                    ReviewActionError.Loading => StatusCode.FailedPrecondition,
                    ReviewActionError.Invalid => StatusCode.InvalidArgument,
                    ReviewActionError.NotFound => StatusCode.NotFound,
                    ReviewActionError.Forbidden => StatusCode.PermissionDenied,
                    ReviewActionError.Rejected => StatusCode.FailedPrecondition,
                    _ => StatusCode.Unavailable,
                },
                ex.Message));
        }
    }

    // Local branches and marks

    public override async Task<LocalBranches> ListLocalBranches(ListLocalBranchesRequest request, ServerCallContext context)
    {
        LocalBranches reply = new();
        IReadOnlyDictionary<string, PullRequestVisit> recorded = await visits.GetVisitsAsync(context.CancellationToken).ConfigureAwait(false);
        foreach (PullRequestVisit visit in recorded.Values.Where(v => v.Target is LocalBranchTarget).OrderByDescending(v => v.LastOpenedAt))
        {
            LocalBranchTarget target = (LocalBranchTarget)visit.Target;
            reply.Items.Add(new LocalBranchItem
            {
                Ref = ProtoMapper.ToProto(target),
                DisplayName = target.DisplayName,
                LastOpenedAt = visit.LastOpenedAt is { } at ? Google.Protobuf.WellKnownTypes.Timestamp.FromDateTimeOffset(at) : null,
                Progress = await progress.ReadAsync(target, null, 0, context.CancellationToken).ConfigureAwait(false),
            });
        }

        return reply;
    }

    public override Task<MarksUpdated> SetMarked(SetMarkedRequest request, ServerCallContext context) =>
        RunAsync(async () => await tracking.SetMarkedAsync(await RequireSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false), [.. request.Units], request.Marked, context.CancellationToken).ConfigureAwait(false));

    public override Task<SinceLastLook> GetSinceLastLook(GetSinceLastLookRequest request, ServerCallContext context) =>
        RunAsync(async () => await tracking.SinceLastLookAsync(await RequireSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false), context.CancellationToken).ConfigureAwait(false));

    public override async Task<SlicingReportReply> GetSlicingReport(GetSlicingReportRequest request, ServerCallContext context)
    {
        PullRequestSession session = await RequireSessionAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);

        // The report reads the workspace itself, for up to a minute.
        using Symbols.SymbolLease? symbols = session.Symbols is { } source ? await source.KeepHeadAsync(context.CancellationToken).ConfigureAwait(false) : null;
        return await RunAsync(() => Review.SlicingReports.ExportAsync(session, time, context.CancellationToken)).ConfigureAwait(false);
    }

    // Code area: symbols

#pragma warning disable CA2000 // SymbolsOfAsync hands out the session's own SymbolSource (the session disposes it), or an empty one with nothing to release.
    public override async Task<FileSymbols> GetFileSymbols(FileSymbolsRequest request, ServerCallContext context) =>
        await Symbols.SymbolRequests.GetFileSymbolsAsync(await SymbolsOfAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false), request, context.CancellationToken).ConfigureAwait(false);

    public override async Task<SymbolDefinitions> GetDefinition(SymbolAtRequest request, ServerCallContext context) =>
        await Symbols.SymbolRequests.GetDefinitionAsync(await SymbolsOfAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false), request, context.CancellationToken).ConfigureAwait(false);

    public override async Task<SymbolHover> GetHover(SymbolAtRequest request, ServerCallContext context) =>
        await Symbols.SymbolRequests.GetHoverAsync(await SymbolsOfAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false), request, context.CancellationToken).ConfigureAwait(false);

    public override async Task FindUsages(FindUsagesRequest request, IServerStreamWriter<UsagesUpdate> responseStream, ServerCallContext context)
    {
        Symbols.SymbolSource symbols = await SymbolsOfAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false);
        await foreach (UsagesUpdate update in Symbols.SymbolRequests.FindUsagesAsync(symbols, request, context.CancellationToken).ConfigureAwait(false))
        {
            await responseStream.WriteAsync(update, context.CancellationToken).ConfigureAwait(false);
        }
    }

    public override async Task<SymbolSearchResults> SearchSymbols(SearchSymbolsRequest request, ServerCallContext context) =>
        await Symbols.SymbolRequests.SearchSymbolsAsync(await SymbolsOfAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false), request, context.CancellationToken).ConfigureAwait(false);

    public override async Task<MemberLenses> GetMemberLenses(MemberLensesRequest request, ServerCallContext context) =>
        await Symbols.SymbolRequests.GetMemberLensesAsync(await SymbolsOfAsync(request.PullRequest, context.CancellationToken).ConfigureAwait(false), request, context.CancellationToken).ConfigureAwait(false);

    /// <summary>The review's symbols; before its diff is published there are none yet (asking again later works).</summary>
    private async Task<Symbols.SymbolSource> SymbolsOfAsync(PullRequestRef pullRequest, CancellationToken ct) =>
        (await RequireSessionAsync(pullRequest, ct).ConfigureAwait(false)).Symbols ?? Symbols.SymbolSource.Unavailable("The review is still loading its diff; symbols load right after.");
#pragma warning restore CA2000

    /// <summary>Posting, threads and the pending review exist only for pull requests; a local branch never reaches GitHub.</summary>
    private async Task<PullRequestSession> RequirePostableSessionAsync(PullRequestRef pullRequest, CancellationToken ct)
    {
        PullRequestSession session = await RequireSessionAsync(pullRequest, ct).ConfigureAwait(false);
        return session.Target.CanPost
            ? session
            : throw new RpcException(new Status(StatusCode.FailedPrecondition, "This is a local branch: nothing is posted to GitHub."));
    }

    /// <summary>The open review; one the engine closed because nobody looked at it for a while is loaded again first.</summary>
    private async Task<PullRequestSession> RequireSessionAsync(PullRequestRef pullRequest, CancellationToken ct) =>
        await RunAsync(() => sessions.OpenedAsync(ProtoMapper.ToKey(pullRequest), ct)).ConfigureAwait(false)
        ?? throw new RpcException(new Status(StatusCode.NotFound, "Pull request is not open. Call WatchPullRequest first."));
}
