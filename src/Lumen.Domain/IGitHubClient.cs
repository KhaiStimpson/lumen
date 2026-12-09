namespace Lumen.Domain;

public interface IGitHubClient
{
    /// <summary>The most recent rate-limit headers (REST) or <c>rateLimit</c> (GraphQL); null before any request.</summary>
    GitHubRateLimit? RateLimit => null;

    Task<string> GetViewerLoginAsync(CancellationToken cancellationToken);

    Task<PullRequestInfo> GetPullRequestAsync(PullRequestKey key, CancellationToken cancellationToken);

    /// <summary>Review threads with their comments, and the viewer's pending review if there is one.</summary>
    Task<ReviewThreadsResult> GetReviewThreadsAsync(PullRequestKey key, CancellationToken cancellationToken);

    /// <summary>
    /// Posts a review comment at once (not part of a review). Fails with <c>PendingReviewExistsException</c> when the
    /// viewer has a pending review, because GitHub refuses single comments then.
    /// </summary>
    Task<PostedComment> PostReviewCommentAsync(NewReviewComment comment, CancellationToken cancellationToken);

    /// <summary>Paths the viewer has ticked "Viewed" on GitHub. A file changed since it was ticked is not included.</summary>
    Task<IReadOnlySet<string>> GetViewedFilesAsync(PullRequestKey key, CancellationToken cancellationToken);

    /// <summary>Ticks or clears GitHub's "Viewed" checkbox on one file for the viewer.</summary>
    Task SetFileViewedAsync(PullRequestKey key, string path, bool viewed, CancellationToken cancellationToken);

    /// <summary>Runs several pull request searches in one round trip (the inbox).</summary>
    Task<InboxSearchResult> SearchInboxAsync(IReadOnlyList<InboxQuery> queries, CancellationToken cancellationToken);

    Task<PullRequestDetails> GetPullRequestDetailsAsync(PullRequestKey key, CancellationToken cancellationToken);

    /// <summary>A top-level comment on the conversation.</summary>
    Task<TimelineItem> PostIssueCommentAsync(PullRequestKey key, string body, CancellationToken cancellationToken);

    /// <summary>Replies to a thread; inside <paramref name="pendingReviewId"/> when given, otherwise at once.</summary>
    Task<ThreadComment> ReplyToThreadAsync(string threadId, string body, string? pendingReviewId, CancellationToken cancellationToken);

    Task SetThreadResolvedAsync(string threadId, bool resolved, CancellationToken cancellationToken);

    /// <summary>Asks users to review (again): adds them to the pull request's requested reviewers.</summary>
    Task RequestReviewersAsync(PullRequestKey key, IReadOnlyList<string> logins, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This GitHub client can't request reviewers.");

    /// <summary>Starts a pending review at <paramref name="commitSha"/> and returns its id.</summary>
    Task<string> StartPendingReviewAsync(PullRequestKey key, string commitSha, CancellationToken cancellationToken);

    /// <summary>Adds a new thread to a pending review; returns the new comment's id.</summary>
    Task<string> AddPendingThreadAsync(string reviewId, NewReviewComment comment, CancellationToken cancellationToken);

    Task UpdatePendingCommentAsync(string commentId, string body, CancellationToken cancellationToken);

    Task DeletePendingCommentAsync(string commentId, CancellationToken cancellationToken);

    Task<SubmittedReview> SubmitReviewAsync(string reviewId, ReviewEvent reviewEvent, string body, CancellationToken cancellationToken);
}
