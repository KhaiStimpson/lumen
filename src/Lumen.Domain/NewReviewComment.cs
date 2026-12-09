namespace Lumen.Domain;

/// <summary>A new review comment. <see cref="StartLine"/> makes it a range (GitHub's multi-line comments).</summary>
public sealed record NewReviewComment(
    PullRequestKey Key,
    string CommitSha,
    string Path,
    int Line,
    string Body,
    DiffSide Side = DiffSide.Right,
    int? StartLine = null,
    DiffSide? StartSide = null);
