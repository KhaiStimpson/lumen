namespace Lumen.Domain;

/// <summary>Review threads and the viewer's pending review, read together in one request.</summary>
public sealed record ReviewThreadsResult(IReadOnlyList<ReviewThread> Threads, PendingReview? PendingReview);
