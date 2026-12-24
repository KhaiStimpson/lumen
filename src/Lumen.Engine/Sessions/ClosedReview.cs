using Lumen.Domain;

namespace Lumen.Engine.Sessions;

/// <summary>
/// What is remembered of a review that is no longer loaded: enough to start it again as it was, "since my last look"
/// included while its head is the same.
/// </summary>
internal sealed record ClosedReview(ReviewTarget Target, string HeadSha, PullRequestVisit? PreviousVisit);
