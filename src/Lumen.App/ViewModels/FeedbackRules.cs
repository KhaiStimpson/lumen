using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>The two ways to look at a pull request: reading the change, or reading what reviewers said about it.</summary>
public enum ReviewMode
{
    Review,
    Feedback,
}

/// <summary>Feedback's pages, down the left rail.</summary>
public enum FeedbackPage
{
    Comments,
    SinceReview,
    Conversation,
    Checks,
}

/// <summary>How the Comments page groups its threads.</summary>
public enum FeedbackGrouping
{
    State,
    Reviewer,
    File,
}

/// <summary>Where a review thread stands, from the pull request author's side.</summary>
public enum FeedbackState
{
    /// <summary>Unresolved, and a reviewer has the last word: the author owes a fix or an answer.</summary>
    WaitingOnAuthor,

    /// <summary>Unresolved, and the author has the last word (or, for the author, a reply queued).</summary>
    WaitingOnReviewer,

    Resolved,
}

/// <summary>What is known about a pull request when it opens, for choosing Review or Feedback.</summary>
public sealed record OpenContext(
    bool IsLocal,
    bool ViewerIsAuthor,
    bool ViewerReviewRequested,
    string? ViewerLastReviewSha,
    string HeadSha,
    bool OthersReviewed,
    ReviewMode? Remembered);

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

/// <summary>
/// The Comments page's filter: free text over the comments, the path and the people, plus tokens:
/// <c>reviewer:priya</c>, <c>label:must</c> (Must fix, Question, Nit or Bot) and <c>file:Export</c>.
/// </summary>
public sealed record FeedbackFilter(IReadOnlyList<string> Words, IReadOnlyList<string> Reviewers, IReadOnlyList<string> Labels, IReadOnlyList<string> Files)
{
    public static readonly FeedbackFilter None = new([], [], [], []);

    public bool IsEmpty => Words.Count == 0 && Reviewers.Count == 0 && Labels.Count == 0 && Files.Count == 0;

    public static FeedbackFilter Parse(string? text)
    {
        List<string> words = [], reviewers = [], labels = [], files = [];
        foreach (string part in (text ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int colon = part.IndexOf(':', StringComparison.Ordinal);
            (string key, string value) = colon > 0 ? (part[..colon].ToLowerInvariant(), part[(colon + 1)..]) : ("", part);
            switch (key)
            {
                case "reviewer" or "author" or "by" when value.Length > 0:
                    reviewers.Add(value.TrimStart('@'));
                    break;
                case "label" or "is" when value.Length > 0:
                    labels.Add(Squash(value));
                    break;
                case "file" or "path" when value.Length > 0:
                    files.Add(value);
                    break;
                default:
                    words.Add(part);
                    break;
            }
        }

        return new FeedbackFilter(words, reviewers, labels, files);
    }

    /// <summary>
    /// Every kind of token must match (within a kind, any of its values): the reviewer is whoever started the thread,
    /// the label is the first comment's, the file a part of the path. Free words match the comments, the path or anyone
    /// in the thread.
    /// </summary>
    public bool Matches(ReviewThread thread)
    {
        ThreadComment? first = thread.Comments.FirstOrDefault();
        string reviewer = first?.Author ?? "";
        string label = Squash(first is null ? "" : FeedbackRules.LabelOf(first.Body, reviewer));
        if (Reviewers.Count > 0 && !Reviewers.Any(r => reviewer.Contains(r, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (Labels.Count > 0 && (label.Length == 0 || !Labels.Any(l => label.StartsWith(l, StringComparison.Ordinal))))
        {
            return false;
        }

        if (Files.Count > 0 && !Files.Any(f => thread.Path.Contains(f, StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        return Words.All(w => thread.Path.Contains(w, StringComparison.OrdinalIgnoreCase)
                              || thread.Comments.Any(c => c.Body.Contains(w, StringComparison.OrdinalIgnoreCase) || c.Author.Contains(w, StringComparison.OrdinalIgnoreCase)));
    }

    /// <summary>"Must fix" and "must-fix" both read "mustfix".</summary>
    private static string Squash(string text) =>
        string.Concat(text.Where(char.IsLetterOrDigit)).ToLowerInvariant();
}
