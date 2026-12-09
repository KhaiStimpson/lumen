namespace Lumen.Domain;

public sealed record ThreadComment
{
    /// <summary>GraphQL node id.</summary>
    public required string Id { get; init; }

    public long DatabaseId { get; init; }

    public required string Author { get; init; }

    public required string Body { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public string Url { get; init; } = "";

    /// <summary>The review this comment belongs to (GraphQL id).</summary>
    public string? ReviewId { get; init; }

    /// <summary>Part of the viewer's pending review: not visible to anyone else yet.</summary>
    public bool IsPending { get; init; }
}
