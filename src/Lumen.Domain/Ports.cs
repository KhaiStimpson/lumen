namespace Lumen.Domain;

/// <summary>Supplies a GitHub token. Today: <c>gh auth token</c>. Later: OAuth Device Flow.</summary>
public interface IGitHubTokenSource
{
    Task<string> GetTokenAsync(CancellationToken cancellationToken);

    /// <summary>Forget rejected credentials so the next user-requested operation can pick up a fresh login.</summary>
    Task InvalidateAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

public sealed record PullRequestInfo(
    PullRequestKey Key,
    PullRequestMetadata Metadata,
    string BaseSha,
    string HeadSha);

public sealed record PostedComment(long Id, string Url);

/// <summary>What GitHub last reported about the viewer's request budget.</summary>
public sealed record GitHubRateLimit(int Remaining, DateTimeOffset ResetAt);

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

/// <summary>GitHub refused a single comment because the viewer has a pending review on the pull request.</summary>
public sealed class PendingReviewExistsException : Exception
{
    public PendingReviewExistsException()
        : base("You have a pending review on this pull request.")
    {
    }

    public PendingReviewExistsException(string message)
        : base(message)
    {
    }

    public PendingReviewExistsException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>The two sides of a review: a pull request in the engine's clone, or a branch of a clone on this machine.</summary>
public interface IPullRequestCheckout
{
    /// <summary>
    /// The folder the files are in, for a clone on this machine; empty for a pull request, which is read from git and
    /// never written to disk.
    /// </summary>
    string RootPath { get; }

    string BaseSha { get; }

    string HeadSha { get; }

    string MergeBaseSha { get; }

    /// <summary>Unified diff between merge-base and head (what GitHub shows for the PR).</summary>
    Task<string> GetDiffAsync(CancellationToken cancellationToken);

    /// <summary>Reads a file at the merge-base commit; null when it did not exist.</summary>
    Task<string?> ReadBaseFileAsync(string path, CancellationToken cancellationToken);

    /// <summary>Reads a file at the head commit; null when absent.</summary>
    Task<string?> ReadHeadFileAsync(string path, CancellationToken cancellationToken);

    /// <summary>
    /// The bytes of files at head or at the merge-base, for what isn't text (an assembly a project names by hint path). A
    /// file that is absent is left out; a checkout that can't read bytes gives none.
    /// </summary>
    Task<IReadOnlyDictionary<string, byte[]>> ReadBinaryFilesAsync(IReadOnlyList<string> paths, bool fromBase, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyDictionary<string, byte[]>>(new Dictionary<string, byte[]>());

    /// <summary>
    /// Unified diff between two commits of the pull request (a commit, a range, "since last review"), optionally
    /// ignoring whitespace and limited to <paramref name="paths"/> (give a renamed file's old path too, or git can't pair
    /// the two and reports the file as added). When <paramref name="fromSha"/> is not an ancestor of
    /// <paramref name="toSha"/> (a force-push) the file contents are compared directly, which git does anyway.
    /// </summary>
    Task<string> GetRangeDiffAsync(string fromSha, string toSha, bool ignoreWhitespace, IReadOnlyList<string>? paths, CancellationToken cancellationToken) =>
        throw new NotSupportedException("This checkout can only diff the whole pull request.");

    /// <summary>True when <paramref name="ancestor"/> is reachable from <paramref name="descendant"/>.</summary>
    Task<bool> IsAncestorAsync(string ancestor, string descendant, CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>Every file at head, repository-relative with '/' separators (the slicer's index reads the whole repository).</summary>
    Task<IReadOnlyList<string>> ListHeadFilesAsync(CancellationToken cancellationToken)
    {
        if (!Directory.Exists(RootPath))
        {
            return Task.FromResult<IReadOnlyList<string>>([]);
        }

        string root = Path.GetFullPath(RootPath);
        IReadOnlyList<string> files =
        [
            .. Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => !f.StartsWith(".git/", StringComparison.Ordinal) && f != ".git"),
        ];
        return Task.FromResult(files);
    }

    /// <summary>Several head files at once; a file that can't be read is left out.</summary>
    async Task<IReadOnlyDictionary<string, string>> ReadHeadFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        Dictionary<string, string> texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            try
            {
                if (await ReadHeadFileAsync(path, cancellationToken).ConfigureAwait(false) is { } text)
                {
                    texts[path] = text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
            }
        }

        return texts;
    }

    /// <summary>
    /// Every file at the merge-base, repository-relative with '/' separators (the base side's code workspace reads the
    /// whole tree); null when this checkout can't list it.
    /// </summary>
    Task<IReadOnlyList<string>?> ListBaseFilesAsync(CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>?>(null);

    /// <summary>
    /// Several merge-base files at once; a file that can't be read (or didn't exist) is left out. The git checkouts read
    /// them all through one <c>git cat-file --batch</c>; this default reads one at a time.
    /// </summary>
    async Task<IReadOnlyDictionary<string, string>> ReadBaseFilesAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        Dictionary<string, string> texts = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (string path in paths)
        {
            try
            {
                if (await ReadBaseFileAsync(path, cancellationToken).ConfigureAwait(false) is { } text)
                {
                    texts[path] = text;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
            {
            }
        }

        return texts;
    }

    /// <summary>The best common ancestor of two commits; null when they share no history.</summary>
    Task<string?> MergeBaseOfAsync(string first, string second, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    /// <summary>Makes sure a commit is available locally (fetching it by SHA if needed); false if GitHub no longer has it.</summary>
    Task<bool> EnsureCommitAsync(string sha, CancellationToken cancellationToken) => Task.FromResult(true);

    /// <summary>
    /// The commits after <paramref name="fromSha"/> up to and including <paramref name="toSha"/>, oldest first, along
    /// first parents (a merge from the base branch is one step). Empty when this checkout can't list them.
    /// </summary>
    Task<IReadOnlyList<CommitHeadline>> ListCommitsAsync(string fromSha, string toSha, CancellationToken cancellationToken) =>
        Task.FromResult<IReadOnlyList<CommitHeadline>>([]);

    /// <summary>Reads a file at any commit the clone has; null when it did not exist there (or this checkout can't read it).</summary>
    Task<string?> ReadFileAtAsync(string sha, string path, CancellationToken cancellationToken) => Task.FromResult<string?>(null);
}

/// <summary>A commit and the first line of its message.</summary>
public sealed record CommitHeadline(string Sha, string Headline);

public interface IRepositoryWorkspace
{
    /// <summary>Clones or updates the repository and returns a detached checkout at <paramref name="headSha"/>.</summary>
    Task<IPullRequestCheckout> CheckoutAsync(
        PullRequestKey key,
        string baseSha,
        string headSha,
        IProgress<string>? progress,
        CancellationToken cancellationToken);

    /// <summary>Fetches the commits and the diff's file contents ahead of an open; best effort.</summary>
    Task PrefetchAsync(PullRequestKey key, string baseSha, string headSha, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Small JSON values cached between runs (the last copy of a pull request, for offline opening).</summary>
public interface IReviewStore
{
    Task<string?> GetCacheAsync(string key, CancellationToken cancellationToken);

    Task SetCacheAsync(string key, string value, CancellationToken cancellationToken);
}
