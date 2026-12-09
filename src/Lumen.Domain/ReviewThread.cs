namespace Lumen.Domain;

/// <summary>A review comment thread anchored to a line (or range) of one file (GitHub's <c>PullRequestReviewThread</c>).</summary>
public sealed record ReviewThread
{
    public required string Id { get; init; }

    public required string Path { get; init; }

    public DiffSide Side { get; init; }

    /// <summary>Line at the head; null when the thread is outdated (its line no longer exists).</summary>
    public int? Line { get; init; }

    public int? StartLine { get; init; }

    /// <summary>Line in the commit the thread was written against.</summary>
    public int? OriginalLine { get; init; }

    public int? OriginalStartLine { get; init; }

    public string? OriginalCommitSha { get; init; }

    public bool IsResolved { get; init; }

    public bool IsOutdated { get; init; }

    public required IReadOnlyList<ThreadComment> Comments { get; init; }

    public bool CanReply { get; init; } = true;

    public bool CanResolve { get; init; }

    public bool CanUnresolve { get; init; }

    public string? DiffHunk { get; init; }

    /// <summary>Every comment belongs to the viewer's pending review: the thread is a draft.</summary>
    public bool IsPendingOnly => Comments.Count > 0 && Comments.All(c => c.IsPending);
}
