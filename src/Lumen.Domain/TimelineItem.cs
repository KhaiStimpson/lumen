namespace Lumen.Domain;

public sealed record TimelineItem
{
    public required string Id { get; init; }

    public required TimelineItemKind Kind { get; init; }

    public required string Author { get; init; }

    public required string Body { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public string Url { get; init; } = "";

    public ReviewVerdict Verdict { get; init; }

    public int ReviewCommentCount { get; init; }

    /// <summary>The head commit a review was submitted at.</summary>
    public string? CommitSha { get; init; }
}
