using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>One review thread in the Feedback queue: who said what, where, how long ago, and where it stands.</summary>
public sealed partial class FeedbackItemViewModel : ObservableObject
{
    private readonly DateTimeOffset _now;

    public FeedbackItemViewModel(ThreadViewModel thread, FeedbackState state, ThreadChange? change, string author, string viewer, bool replyQueued, bool resolveQueued, DateTimeOffset now)
    {
        Thread = thread;
        State = state;
        Change = change;
        PullRequestAuthor = author;
        Viewer = viewer;
        IsReplyQueued = replyQueued;
        IsResolveQueued = resolveQueued;
        _now = now;
        ThreadComment? first = thread.Model.Comments.FirstOrDefault();
        Reviewer = first?.Author ?? "";
        (ReviewLabel label, string remainder) = ReviewLabels.Read(first?.Body);
        Label = label;
        LabelText = FeedbackRules.LabelOf(first?.Body ?? "", Reviewer);
        Text = MarkdownText.Plain(remainder);
    }

    public ThreadViewModel Thread { get; }

    public ReviewThread Model => Thread.Model;

    public string Id => Thread.Id;

    public FeedbackState State { get; }

    /// <summary>What git says happened to the lines since the comment; null until the engine has worked it out.</summary>
    public ThreadChange? Change { get; }

    public string PullRequestAuthor { get; }

    public string Viewer { get; }

    public bool ViewerIsAuthor => FeedbackRules.SameLogin(Viewer, PullRequestAuthor);

    /// <summary>Whoever started the thread.</summary>
    public string Reviewer { get; }

    public string Initial => Reviewer.Length == 0 ? "?" : Reviewer[..1].ToUpperInvariant();

    public ReviewLabel Label { get; }

    public string LabelText { get; }

    public bool HasLabel => LabelText.Length > 0;

    public bool IsMustFix => Label == ReviewLabel.MustFix && !IsBot;

    public bool IsQuestion => Label == ReviewLabel.Question && !IsBot;

    public bool IsBot => FeedbackRules.IsBot(Reviewer);

    /// <summary>The first comment without its label, as plain text.</summary>
    public string Text { get; }

    public bool IsReplyQueued { get; }

    public bool IsResolveQueued { get; }

    public bool IsResolved => State == FeedbackState.Resolved;

    public bool IsWaitingOnReviewer => State == FeedbackState.WaitingOnReviewer;

    public bool IsOutdated => Model.IsOutdated;

    public string Path => Model.Path;

    public string FileName => System.IO.Path.GetFileName(Model.Path);

    /// <summary>Where it was written (the reviewer's line), the way the reviewer would quote it.</summary>
    public int Line => Model.OriginalLine > 0 ? Model.OriginalLine : Model.Line;

    public string LocationLabel => string.Create(CultureInfo.InvariantCulture, $"{FileName}:{Line}");

    /// <summary>"Export/InvoiceExporter.cs:46": the folder it's in and the file, for the inspector's header.</summary>
    public string ShortPathLabel
    {
        get
        {
            string[] parts = Path.Split('/');
            string tail = parts.Length > 1 ? $"{parts[^2]}/{parts[^1]}" : Path;
            return string.Create(CultureInfo.InvariantCulture, $"{tail}:{Line}");
        }
    }

    /// <summary>On Since review: "changed here", "untouched", or nothing before git has answered.</summary>
    public string SinceStateLabel => Change is null ? "" : IsChanged ? (LooksAddressed ? "changed here · looks addressed" : "changed here") : "untouched";

    public string AgeLabel => InboxItemViewModel.Age(Model.Comments.FirstOrDefault()?.CreatedAt?.ToDateTimeOffset() ?? _now, _now).Replace(" ago", "", StringComparison.Ordinal);

    /// <summary>Position in its reviewer's list (By reviewer).</summary>
    [ObservableProperty]
    public partial int Number { get; set; }

    public string NumberLabel => Number.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    public partial bool IsSelected { get; set; }

    public bool IsChanged => Change?.Changed == true;

    public bool HasSuggestion => Model.Comments.FirstOrDefault()?.Body.Contains("```suggestion", StringComparison.Ordinal) == true;

    private string ChangeSha => FeedbackRules.ShortSha(Change?.CommitSha ?? "");

    /// <summary>The author has replied (posted) since the reviewer's last word.</summary>
    public bool AuthorReplied => Model.Comments.Skip(1).Any(c => !c.IsPending && FeedbackRules.SameLogin(c.Author, PullRequestAuthor));

    /// <summary>"Looks addressed": the lines changed after the comment, and it isn't a question waiting for words.</summary>
    public bool LooksAddressed => IsChanged && !IsResolved && Label != ReviewLabel.Question;

    /// <summary>One line: the comment, or for a thread the author answered, the answer ("You: …").</summary>
    public string Excerpt
    {
        get
        {
            if (State == FeedbackState.WaitingOnReviewer && Model.Comments.LastOrDefault(c => FeedbackRules.SameLogin(c.Author, PullRequestAuthor)) is { } reply)
            {
                string who = FeedbackRules.SameLogin(reply.Author, Viewer) ? "You" : reply.Author;
                string said = MarkdownText.Plain(reply.Body).Split('\n')[0].Trim();
                return $"{who}{(reply.IsPending ? " (queued)" : "")}: “{said}”";
            }

            return Text.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        }
    }

    /// <summary>"Looks addressed · line changed in 7c1e9a2", "Line changed in 9b04d11", "Untouched since comment", or "".</summary>
    public string ChangeLabel => Change is null || IsResolved ? ""
        : Change.HistoryRewritten && Change.Changed ? "Looks addressed · history rewritten, contents differ"
        : LooksAddressed ? $"Looks addressed · line changed in {ChangeSha}"
        : IsChanged ? $"Line changed in {ChangeSha}"
        : "Untouched since comment";

    public bool HasChangeLabel => ChangeLabel.Length > 0;

    /// <summary>What still has to happen, in words: "not replied", "needs a reply", "reply queued", "suggested change"…</summary>
    public string NoteLabel
    {
        get
        {
            List<string> notes = new();
            if (IsResolved)
            {
                notes.Add(IsOutdated ? "resolved · outdated" : "resolved");
                return string.Join(" · ", notes);
            }

            if (IsReplyQueued)
            {
                notes.Add(IsResolveQueued ? "reply queued, then resolve" : "reply queued");
            }
            else if (State == FeedbackState.WaitingOnAuthor)
            {
                if (IsQuestion)
                {
                    notes.Add("needs a reply");
                }
                else if (LooksAddressed)
                {
                    notes.Add(ViewerIsAuthor ? "not replied" : $"{PullRequestAuthor} hasn't replied");
                }
            }
            else if (State == FeedbackState.WaitingOnReviewer && !IsReplyQueued)
            {
                notes.Add(ViewerIsAuthor ? "you replied last" : "the author replied last");
            }

            if (HasSuggestion && State == FeedbackState.WaitingOnAuthor)
            {
                notes.Add("suggested change");
            }

            return string.Join(" · ", notes);
        }
    }

    public bool HasNoteLabel => NoteLabel.Length > 0;

    /// <summary>A short word for the By reviewer list: "looks addressed", "untouched", "needs a reply", "waiting on priya-n".</summary>
    public string StateWord => State switch
    {
        FeedbackState.Resolved => "resolved",
        FeedbackState.WaitingOnReviewer => IsReplyQueued ? "reply queued" : $"waiting on {Reviewer}",
        _ when IsQuestion => "needs a reply",
        _ when LooksAddressed => "looks addressed",
        _ when IsChanged => "line changed",
        _ when Change is not null => "untouched",
        _ => "open",
    };

    // The inspector -------------------------------------------------------------------------------------------

    /// <summary>"What priya-n saw (3f2a1c0)".</summary>
    public string SawLabel => $"What {Reviewer} saw ({FeedbackRules.ShortSha(Model.OriginalCommitSha)})";

    public string NowLabel => IsChanged ? $"now ({ChangeSha})" : "unchanged since";

    /// <summary>The lines then and now, with the indentation they share taken off so the code fits the inspector.</summary>
    public IReadOnlyList<MiniDiffLineViewModel> MiniDiff
    {
        get
        {
            if (Change is null)
            {
                return [];
            }

            int indent = Change.Lines.Where(l => l.Text.Trim().Length > 0).Select(l => l.Text.Length - l.Text.TrimStart(' ', '\t').Length).DefaultIfEmpty(0).Min();
            return [.. Change.Lines.Select(l => new MiniDiffLineViewModel(l, indent))];
        }
    }

    public bool HasMiniDiff => MiniDiff.Count > 0;

    /// <summary>The green hint, written as a hint: whether the change answers the comment is the reviewer's call.</summary>
    public string LooksAddressedHint
    {
        get
        {
            if (!LooksAddressed || Change is null)
            {
                return "";
            }

            string headline = Change.CommitHeadline.Length > 0 ? $" “{Change.CommitHeadline}”" : "";
            return ViewerIsAuthor
                ? $"You changed this line in {ChangeSha}{headline}. It's a hint: whether it satisfies {Reviewer} is up to them."
                : $"{PullRequestAuthor} changed this line in {ChangeSha}{headline}{(AuthorReplied ? "" : ", but hasn't replied")}. Whether it answers the comment is up to {Reviewer}.";
        }
    }

    public bool HasLooksAddressedHint => LooksAddressedHint.Length > 0;

    /// <summary>What the author's reply starts with when the lines changed: they finish the sentence.</summary>
    public string? SuggestedReply => ViewerIsAuthor && LooksAddressed && !IsReplyQueued && Change is { } change ? $"Fixed in {FeedbackRules.ShortSha(change.CommitSha)}. " : null;

    public IReadOnlyList<ThreadCommentViewModel> Comments => Thread.Comments;

    public bool CanResolve => Thread.CanResolve;
}
