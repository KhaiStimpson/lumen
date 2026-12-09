namespace Lumen.Domain;

/// <summary>The viewer's pending (draft) review. It lives on GitHub, so it survives restarts and matches github.com.</summary>
public sealed record PendingReview
{
    public required string Id { get; init; }

    public string Body { get; init; } = "";

    public IReadOnlyList<PendingComment> Comments { get; init; } = [];
}
