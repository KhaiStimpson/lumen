namespace Lumen.Domain;

public sealed record PullRequestMetadata(
    string Title,
    string Author,
    string State,
    bool IsDraft,
    string BaseRef,
    string HeadRef,
    string Url,
    string? Body,
    DateTimeOffset UpdatedAt);
