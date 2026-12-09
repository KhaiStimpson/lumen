using Lumen.Contracts;

namespace Lumen.App.Services;

/// <summary>Everything the UI needs from the review engine. Backed by gRPC in the app, by fixtures in tests.</summary>
public interface IReviewSource : IAsyncDisposable
{
    /// <summary>Human-readable description of where data comes from, e.g. "Local engine (pid 1234)".</summary>
    string Description { get; }

    IAsyncEnumerable<PullRequestEvent> WatchAsync(PullRequestRef pullRequest, bool refresh, CancellationToken cancellationToken);

    Task<FileDiff> GetFileDiffAsync(PullRequestRef pullRequest, string path, CancellationToken cancellationToken) =>
        GetFileDiffAsync(new GetFileDiffRequest { PullRequest = pullRequest, Path = path }, cancellationToken);

    /// <summary>A file's diff, optionally limited to a commit range or ignoring whitespace.</summary>
    Task<FileDiff> GetFileDiffAsync(GetFileDiffRequest request, CancellationToken cancellationToken);

    Task<SourceFile> GetSourceFileAsync(PullRequestRef pullRequest, string path, CancellationToken cancellationToken, bool fromBase = false);

    /// <summary>Warms a pull request the user is likely to open next (the inbox's selection), so opening it is quicker.</summary>
    Task PreparePullRequestAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) => Task.CompletedTask;

    Task<PostReviewCommentReply> PostCommentAsync(PostReviewCommentRequest request, CancellationToken cancellationToken);

    /// <summary>Ticks or clears the file's "Viewed" checkbox on GitHub.</summary>
    Task SetFileViewedAsync(PullRequestRef pullRequest, string path, bool viewed, CancellationToken cancellationToken);

    /// <summary>The global review settings, and the repository's own when the request names one.</summary>
    Task<ReviewSettingsReply> GetReviewSettingsAsync(ReviewSettingsRequest request, CancellationToken cancellationToken);

    /// <summary>Replaces one layer: the global settings, or the named repository's overrides.</summary>
    Task<ReviewSettingsReply> UpdateReviewSettingsAsync(UpdateReviewSettingsRequest request, CancellationToken cancellationToken);

    // ---- v2 ----

    Task<Inbox> ListInboxAsync(bool refresh, CancellationToken cancellationToken);

    /// <summary>The inbox now, then each refresh, until cancelled.</summary>
    IAsyncEnumerable<Inbox> WatchInboxAsync(CancellationToken cancellationToken);

    Task<InboxSettings> GetInboxSettingsAsync(CancellationToken cancellationToken);

    Task<InboxSettings> UpdateInboxSettingsAsync(InboxSettings settings, CancellationToken cancellationToken);

    Task<PullRequestDetails> GetPullRequestDetailsAsync(PullRequestRef pullRequest, bool refresh, CancellationToken cancellationToken);

    Task<DiffRange> GetDiffRangeAsync(GetDiffRangeRequest request, CancellationToken cancellationToken);

    Task<TimelineItem> PostIssueCommentAsync(PullRequestRef pullRequest, string body, CancellationToken cancellationToken);

    Task<ReviewThread> ReplyToThreadAsync(PullRequestRef pullRequest, string threadId, string body, CancellationToken cancellationToken);

    Task<ReviewThread> SetThreadResolvedAsync(PullRequestRef pullRequest, string threadId, bool resolved, CancellationToken cancellationToken);

    Task<PendingReview> GetPendingReviewAsync(PullRequestRef pullRequest, CancellationToken cancellationToken);

    Task<PendingReview> AddPendingCommentAsync(AddPendingCommentRequest request, CancellationToken cancellationToken);

    Task<PendingReview> UpdatePendingCommentAsync(PullRequestRef pullRequest, string commentId, string body, CancellationToken cancellationToken);

    Task<PendingReview> DeletePendingCommentAsync(PullRequestRef pullRequest, string commentId, CancellationToken cancellationToken);

    Task<SubmitReviewReply> SubmitReviewAsync(SubmitReviewRequest request, CancellationToken cancellationToken);

    // ---- Feedback view ----

    /// <summary>
    /// For each review thread: whether a later commit changed its lines, which one, and the lines then and now.
    /// Worked out from git, so it can arrive after the threads; ask again when the threads or the head change.
    /// </summary>
    Task<ThreadChanges> GetThreadChangesAsync(PullRequestRef pullRequest, CancellationToken cancellationToken);

    /// <summary>Asks people to review (again). Fails with PermissionDenied when the viewer may not request reviewers.</summary>
    Task<RequestReviewersReply> RequestReviewersAsync(PullRequestRef pullRequest, IReadOnlyList<string> logins, CancellationToken cancellationToken);

    // ---- Local branches, tracking and slices ----

    /// <summary>Opens (or re-attaches to) a pull request or a local branch, as the request says.</summary>
    IAsyncEnumerable<PullRequestEvent> WatchAsync(WatchPullRequestRequest request, CancellationToken cancellationToken);

    /// <summary>Local targets opened before, newest first.</summary>
    Task<LocalBranches> ListLocalBranchesAsync(CancellationToken cancellationToken);

    /// <summary>Marks or clears units as reviewed; the reply carries every mark and any Viewed boxes ticked.</summary>
    Task<MarksUpdated> SetMarkedAsync(SetMarkedRequest request, CancellationToken cancellationToken);

    Task<SinceLastLook> GetSinceLastLookAsync(PullRequestRef pullRequest, CancellationToken cancellationToken);

    /// <summary>The anonymized slicing report for the open review, leak-checked by the engine; nothing is written.</summary>
    Task<SlicingReportReply> GetSlicingReportAsync(PullRequestRef pullRequest, CancellationToken cancellationToken) =>
        Task.FromException<SlicingReportReply>(new NotSupportedException("This source has no slicing report."));

    // ---- code area: symbols ----
    // Each reply carries a SymbolStatus; anything but READY comes with a status_message in words. A source that can't
    // answer (fixtures) says SYMBOL_STATUS_NOT_AVAILABLE rather than failing, so the editor degrades quietly.

    /// <summary>The message every default below answers with.</summary>
    const string NoSymbolsMessage = "This source has no symbols.";

    /// <summary>Classification, navigable spans, outline and folds for one file.</summary>
    Task<FileSymbols> GetFileSymbolsAsync(FileSymbolsRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new FileSymbols { Status = SymbolStatus.NotAvailable, StatusMessage = NoSymbolsMessage, Path = request.Path, Side = request.Side });

    /// <summary>Go to definition (F12, Ctrl+click): one or more declarations, or a metadata symbol's assembly.</summary>
    Task<SymbolDefinitions> GetDefinitionAsync(SymbolAtRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new SymbolDefinitions { Status = SymbolStatus.NotAvailable, StatusMessage = NoSymbolsMessage });

    /// <summary>The hover card: signature, documentation, container.</summary>
    Task<SymbolHover> GetHoverAsync(SymbolAtRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new SymbolHover { Status = SymbolStatus.NotAvailable, StatusMessage = NoSymbolsMessage });

    /// <summary>
    /// References, implementations, callers or bases, streamed: a header, batches with progress, then a message with
    /// done = true. Cancelling the token stops the search in the engine.
    /// </summary>
    IAsyncEnumerable<UsagesUpdate> FindUsagesAsync(FindUsagesRequest request, CancellationToken cancellationToken) =>
        new[] { new UsagesUpdate { Status = SymbolStatus.NotAvailable, StatusMessage = NoSymbolsMessage, Done = true } }.ToAsyncEnumerable();

    /// <summary>Go to symbol (Ctrl+T): types and members by name, best first.</summary>
    Task<SymbolSearchResults> SearchSymbolsAsync(SearchSymbolsRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new SymbolSearchResults { Status = SymbolStatus.NotAvailable, StatusMessage = NoSymbolsMessage });

    /// <summary>"N references, M outside this change" for each changed member of a file.</summary>
    Task<MemberLenses> GetMemberLensesAsync(MemberLensesRequest request, CancellationToken cancellationToken) =>
        Task.FromResult(new MemberLenses { Status = SymbolStatus.NotAvailable, StatusMessage = NoSymbolsMessage });
}
