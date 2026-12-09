namespace Lumen.App.ViewModels;

/// <summary>What is known about a pull request when it opens, for choosing Review or Feedback.</summary>
public sealed record OpenContext(
    bool IsLocal,
    bool ViewerIsAuthor,
    bool ViewerReviewRequested,
    string? ViewerLastReviewSha,
    string HeadSha,
    bool OthersReviewed,
    ReviewMode? Remembered);
