namespace Lumen.Domain;

public sealed record InboxItem
{
    public required PullRequestKey Key { get; init; }

    public required string Title { get; init; }

    public required string Author { get; init; }

    public DateTimeOffset CreatedAt { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    public int Additions { get; init; }

    public int Deletions { get; init; }

    public int ChangedFiles { get; init; }

    public bool IsDraft { get; init; }

    public InboxCheckState Checks { get; init; }

    public InboxReviewState Review { get; init; }

    public string Url { get; init; } = "";

    public string HeadSha { get; init; } = "";
}
