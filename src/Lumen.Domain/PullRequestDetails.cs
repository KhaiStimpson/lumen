namespace Lumen.Domain;

// The review client: inbox, conversation, threads and pending reviews as GitHub holds them.

/// <summary>Everything around the diff: description, conversation, commits, checks, reviewers and labels.</summary>
public sealed record PullRequestDetails
{
    public required PullRequestKey Key { get; init; }

    public required string Title { get; init; }

    public required string Author { get; init; }

    public string Body { get; init; } = "";

    public string State { get; init; } = "open";

    public bool IsDraft { get; init; }

    public string BaseRef { get; init; } = "";

    public string HeadRef { get; init; } = "";

    public string HeadSha { get; init; } = "";

    public string Url { get; init; } = "";

    public DateTimeOffset CreatedAt { get; init; }

    public Mergeability Mergeability { get; init; }

    public string MergeState { get; init; } = "";

    public IReadOnlyList<PullRequestLabel> Labels { get; init; } = [];

    public IReadOnlyList<PullRequestReviewer> Reviewers { get; init; } = [];

    public IReadOnlyList<TimelineItem> Timeline { get; init; } = [];

    public IReadOnlyList<CommitInfo> Commits { get; init; } = [];

    public IReadOnlyList<CheckRunInfo> Checks { get; init; } = [];

    public string ViewerLogin { get; init; } = "";

    /// <summary>The head at the viewer's latest submitted review on GitHub, if they have reviewed.</summary>
    public string? ViewerLastReviewedSha { get; init; }
}
