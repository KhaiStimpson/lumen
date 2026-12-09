namespace Lumen.Domain;

/// <summary>When the viewer last opened and last reviewed a review target in Lumen.</summary>
public sealed record PullRequestVisit(
    ReviewTarget Target,
    DateTimeOffset? LastOpenedAt,
    string? LastOpenedHead,
    DateTimeOffset? LastReviewedAt,
    string? LastReviewedHead);
