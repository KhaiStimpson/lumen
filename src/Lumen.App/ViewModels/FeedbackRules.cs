using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>The Feedback view's rules, kept apart from the view model so they read (and test) on their own.</summary>
public static class FeedbackRules
{
    public static bool SameLogin(string? a, string? b) => string.Equals(a ?? "", b ?? "", StringComparison.OrdinalIgnoreCase);

    /// <summary>GitHub apps comment as "name[bot]".</summary>
    public static bool IsBot(string? login) => login is not null && login.EndsWith("[bot]", StringComparison.OrdinalIgnoreCase);

    /// <summary>A thread that is only the viewer's own unsubmitted draft: not feedback anyone gave yet.</summary>
    public static bool IsDraftOnly(ReviewThread thread) => thread.Comments.Count > 0 && thread.Comments.All(c => c.IsPending);

    /// <summary>The author has a reply to this thread in their pending review.</summary>
    public static bool HasQueuedReply(ReviewThread thread, string author) =>
        thread.Comments.Any(c => c.IsPending && SameLogin(c.Author, author));

    /// <summary>
    /// Resolved threads are resolved. Otherwise the last posted comment decides: the author's means the reviewer is up
    /// next; anyone else's means the author is. A reply the author has queued counts as theirs (it posts with the
    /// replies); nobody else's pending comment changes anything.
    /// </summary>
    public static FeedbackState StateOf(ReviewThread thread, string author)
    {
        if (thread.IsResolved)
        {
            return FeedbackState.Resolved;
        }

        if (HasQueuedReply(thread, author))
        {
            return FeedbackState.WaitingOnReviewer;
        }

        ThreadComment? last = thread.Comments.LastOrDefault(c => !c.IsPending);
        return last is not null && SameLogin(last.Author, author) ? FeedbackState.WaitingOnReviewer : FeedbackState.WaitingOnAuthor;
    }

    /// <summary>"Must fix", "Question", "Nit", "Bot" for a bot's comment, or "" when the comment has no label.</summary>
    public static string LabelOf(string body, string author) =>
        IsBot(author) ? "Bot" : ReviewLabels.Text(ReviewLabels.Read(body).Label);

    /// <summary>
    /// Where a pull request opens. A choice made by hand wins; otherwise the author lands on Feedback, a requested
    /// reviewer on Review, a reviewer whose review is behind the head on Feedback since their review, anyone else on
    /// Feedback when people have reviewed, and on Review when nobody has.
    /// </summary>
    public static (ReviewMode Mode, bool SinceMyReview) InitialMode(OpenContext context)
    {
        if (context.IsLocal)
        {
            return (ReviewMode.Review, false);
        }

        if (context.Remembered is { } remembered)
        {
            return (remembered, false);
        }

        if (context.ViewerIsAuthor)
        {
            return (ReviewMode.Feedback, false);
        }

        if (context.ViewerReviewRequested)
        {
            return (ReviewMode.Review, false);
        }

        if (context.ViewerLastReviewSha is { Length: > 0 } reviewed && !string.Equals(reviewed, context.HeadSha, StringComparison.Ordinal))
        {
            return (ReviewMode.Feedback, true);
        }

        return context.OthersReviewed ? (ReviewMode.Feedback, false) : (ReviewMode.Review, false);
    }

    /// <summary>The reviews people (not bots, not the author) submitted, newest last.</summary>
    public static IEnumerable<TimelineItem> PeopleReviews(IEnumerable<TimelineItem> timeline, string author) =>
        timeline.Where(t => t.Kind == TimelineItemKind.Review && t.Verdict != ReviewVerdict.Pending && !IsBot(t.Author) && !SameLogin(t.Author, author))
            .OrderBy(t => t.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue);

    public static string ShortSha(string sha) => sha.Length > 7 ? sha[..7] : sha;
}
