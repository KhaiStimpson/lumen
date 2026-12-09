namespace Lumen.App.ViewModels;

/// <summary>Where a review thread stands, from the pull request author's side.</summary>
public enum FeedbackState
{
    /// <summary>Unresolved, and a reviewer has the last word: the author owes a fix or an answer.</summary>
    WaitingOnAuthor,

    /// <summary>Unresolved, and the author has the last word (or, for the author, a reply queued).</summary>
    WaitingOnReviewer,

    Resolved,
}
