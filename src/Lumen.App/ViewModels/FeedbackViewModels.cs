using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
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
            List<string> notes = new List<string>();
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

/// <summary>One line of the inspector's then-and-now diff.</summary>
public sealed class MiniDiffLineViewModel(DiffLine line, int indent = 0)
{
    public bool IsAdded => line.Kind == DiffLineKind.Added;

    public bool IsRemoved => line.Kind == DiffLineKind.Removed;

    public string Sign => IsAdded ? "+" : IsRemoved ? "−" : " ";

    public string NumberLabel => (IsRemoved ? line.OldNumber : line.NewNumber) is > 0 and var n ? n.ToString(CultureInfo.InvariantCulture) : "";

    public string Text => line.Text.Length >= indent ? line.Text[indent..] : line.Text.TrimStart();
}

/// <summary>A section of the Comments page: a state, a reviewer (with what they wrote) or a file.</summary>
public sealed partial class FeedbackGroupViewModel : ObservableObject
{
    public FeedbackGroupViewModel(string key, string title, IReadOnlyList<FeedbackItemViewModel> items, bool collapsed)
    {
        Key = key;
        Title = title;
        Items = items;
        IsCollapsed = collapsed;
    }

    public string Key { get; }

    public string Title { get; }

    public IReadOnlyList<FeedbackItemViewModel> Items { get; }

    public int Count => Items.Count;

    /// <summary>"4 · J / K to move", "2 · you replied last", "5 · collapsed".</summary>
    public string Hint { get; init; } = "";

    public string CountLabel => IsCollapsed
        ? string.Create(CultureInfo.InvariantCulture, $"{Count} · collapsed")
        : Hint.Length > 0 ? string.Create(CultureInfo.InvariantCulture, $"{Count} · {Hint}") : Count.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CountLabel), nameof(IsOpen), nameof(ShowsBody), nameof(SettledText))]
    public partial bool IsCollapsed { get; set; }

    public bool IsOpen => !IsCollapsed;

    public bool IsEmpty => Count == 0 && ResolvedItems.Count == 0;

    // By reviewer: the review as a whole ----------------------------------------------------------------------

    public bool IsReviewer { get; init; }

    public bool IsPlain => !IsReviewer;

    public string Initial => Title.Length == 0 ? "?" : Title[..1].ToUpperInvariant();

    public string VerdictText { get; init; } = "";

    public bool HasVerdict => VerdictText.Length > 0;

    public bool IsChangesRequested { get; init; }

    public bool IsApproved { get; init; }

    /// <summary>The summary they wrote with their latest review.</summary>
    public string Body { get; init; } = "";

    public bool HasBody => Body.Trim().Length > 0;

    public bool ShowsBody => HasBody && !IsCollapsed;

    public bool IsPlainVerdict => HasVerdict && !IsApproved && !IsChangesRequested;

    /// <summary>"2 hours ago · reviewed 3f2a1c0 · 3 commits behind head".</summary>
    public string Meta { get; init; } = "";

    /// <summary>"2 of 6 settled".</summary>
    public string SettledLabel { get; init; } = "";

    public string SettledText => IsCollapsed ? SettledLabel + " · collapsed" : SettledLabel;

    /// <summary>Their resolved threads, behind a "2 resolved" row.</summary>
    public IReadOnlyList<FeedbackItemViewModel> ResolvedItems { get; init; } = [];

    public bool HasResolved => ResolvedItems.Count > 0;

    public string ResolvedLabel => string.Create(CultureInfo.InvariantCulture, $"{ResolvedItems.Count} resolved");

    [ObservableProperty]
    public partial bool IsResolvedShown { get; set; }

    [RelayCommand]
    private void Toggle() => IsCollapsed = !IsCollapsed;

    [RelayCommand]
    private void ToggleResolved() => IsResolvedShown = !IsResolvedShown;
}

/// <summary>A reviewer in the rail and the readiness bar: their verdict and how much of theirs waits on the author.</summary>
public sealed class FeedbackReviewerViewModel(string login, ReviewVerdict? verdict, bool requested, int open, bool isBot)
{
    public string Login { get; } = login;

    public string Initial => Login.Length == 0 ? "?" : Login[..1].ToUpperInvariant();

    public bool IsBot { get; } = isBot;

    /// <summary>They reviewed or commented (rather than only being asked to).</summary>
    public bool HasFeedback { get; init; } = true;

    public int Open { get; } = open;

    public string OpenLabel => Open == 0 ? "settled" : string.Create(CultureInfo.InvariantCulture, $"{Open} open");

    public bool IsChangesRequested => verdict == ReviewVerdict.ChangesRequested;

    public bool IsApproved => verdict == ReviewVerdict.Approved;

    /// <summary>Red in the rail only where their open comments hold the pull request back.</summary>
    public bool IsBlocking => IsChangesRequested && Open > 0;

    public string VerdictText => verdict switch
    {
        ReviewVerdict.Approved => "Approved",
        ReviewVerdict.ChangesRequested => "Changes requested",
        ReviewVerdict.Dismissed => "Dismissed",
        ReviewVerdict.Commented => "Commented",
        _ => requested ? "Requested" : "",
    };

    /// <summary>Commented and Requested read as plain words; the two verdicts get a pill.</summary>
    public bool IsPlainVerdict => !IsApproved && !IsChangesRequested;
}

/// <summary>A stop on the Since review timeline: opened, a push, a review, now.</summary>
public sealed class TimelineStopViewModel(string title, string detail, string kind)
{
    public string Title { get; } = title;

    public string Detail { get; } = detail;

    /// <summary>"commit", "approved", "changes", "comment" or "now", for the dot's colour (the title says the same).</summary>
    public string Kind { get; } = kind;

    public bool IsApproved => Kind == "approved";

    public bool IsChanges => Kind == "changes";

    public bool IsNow => Kind == "now";

    public bool IsPlain => !IsApproved && !IsChanges && !IsNow;
}

/// <summary>A base to compare the head with: a reviewer's latest review, or the viewer's own.</summary>
public sealed partial class SinceChipViewModel(string login, string label, string baseSha) : ObservableObject
{
    public string Login { get; } = login;

    public string Label { get; } = label;

    public string BaseSha { get; } = baseSha;

    [ObservableProperty]
    public partial bool IsSelected { get; set; }
}

/// <summary>A row of the Since review diff: a hunk line, a gap between hunks, or a thread pinned under its line.</summary>
public sealed class SinceRowViewModel
{
    private SinceRowViewModel()
    {
    }

    public DiffLine? Line { get; private init; }

    public FeedbackItemViewModel? Thread { get; private init; }

    public bool IsLine => Line is not null;

    public bool IsThread => Thread is not null;

    public bool IsGap { get; private init; }

    public bool IsAdded => Line?.Kind == DiffLineKind.Added;

    public bool IsRemoved => Line?.Kind == DiffLineKind.Removed;

    public string NumberLabel => Line is null ? "" : ((IsRemoved ? Line.OldNumber : Line.NewNumber) is > 0 and var n ? n.ToString(CultureInfo.InvariantCulture) : "");

    public string Sign => IsAdded ? "+" : IsRemoved ? "−" : "";

    public string Text => Line?.Text ?? "";

    public static SinceRowViewModel For(DiffLine line) => new() { Line = line };

    public static SinceRowViewModel For(FeedbackItemViewModel thread) => new() { Thread = thread };

    public static SinceRowViewModel Gap() => new() { IsGap = true };
}

/// <summary>A file of the Since review diff, with the threads pinned in it.</summary>
public sealed class SinceFileViewModel(string path, int additions, int deletions, IReadOnlyList<SinceRowViewModel> rows)
{
    public string Path { get; } = path;

    public IReadOnlyList<SinceRowViewModel> Rows { get; } = rows;

    public string StatsLabel => string.Create(CultureInfo.InvariantCulture, $"+{additions} −{deletions} since review");
}

/// <summary>One line of "Before you re-request": a thread and whether it's ready to go back.</summary>
public sealed class ChecklistItemViewModel(FeedbackItemViewModel item, string mark, string kind, string detail)
{
    public FeedbackItemViewModel Item { get; } = item;

    /// <summary>"✓", "✗" or "–", with the words beside it saying the same.</summary>
    public string Mark { get; } = mark;

    public bool IsOk => kind == "ok";

    public bool IsCrit => kind == "crit";

    public bool IsNeutral => kind == "none";

    public string Title => (Item.HasLabel ? Item.LabelText + " · " : "") + Item.LocationLabel;

    public string Detail { get; } = detail;
}

/// <summary>A reply the author queued in their pending review, and whether its thread resolves after it posts.</summary>
public sealed class QueuedReplyViewModel(PendingCommentViewModel comment, bool resolve)
{
    public PendingCommentViewModel Comment { get; } = comment;

    public string LocationLabel => string.Create(CultureInfo.InvariantCulture, $"{Comment.FileName}:{Comment.Line}");

    public string Body => MarkdownText.Plain(Comment.Body);

    public bool ThenResolve { get; } = resolve;
}

/// <summary>A reviewer the author may ask to look again (the Replies tab's re-request choices).</summary>
public sealed partial class RerequestChoiceViewModel(string login) : ObservableObject
{
    public string Login { get; } = login;

    [ObservableProperty]
    public partial bool IsChecked { get; set; }
}
