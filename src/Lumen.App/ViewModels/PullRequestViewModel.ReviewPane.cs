using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// The Review tab and the submit dialog. The tab lists every pending comment by slice in reading order, with the code
/// line it is on, under the checks that are still open (slices not marked, flags nobody commented on, Dossier
/// findings with no comment). Submit (Ctrl+Enter) opens a dialog with the checks, the review as it will post and the
/// verdict, suggested from the comments' labels but always the reviewer's choice. Nothing posts before Submit.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private readonly Dictionary<string, MemberCheck> _memberChecks = new(StringComparer.Ordinal);
    private bool _refreshingReview;

    /// <summary>A Dossier finding to look at, kept for the checks after the caret moves on.</summary>
    private sealed record MemberCheck(string Path, int Line, int EndLine, int Column, string Name, int NotChanged);

    internal void RememberMemberCheck(string key, string path, int line, int endLine, int column, string name, int notChanged) =>
        _memberChecks[key] = new MemberCheck(path, line, endLine, column, name, notChanged);

    internal void ForgetMemberCheck(string key) => _memberChecks.Remove(key);

    public ObservableCollection<ReviewCheckViewModel> ReviewChecks { get; } = [];

    public ObservableCollection<ReviewDraftGroupViewModel> ReviewGroups { get; } = [];

    public int OpenCheckCount => ReviewChecks.Count(c => c.IsOpen);

    public bool HasReviewChecks => ReviewChecks.Count > 0;

    /// <summary>"4 comments · 2 open".</summary>
    public string ReviewFooterLabel => string.Create(
        CultureInfo.InvariantCulture,
        $"{PendingComments.Count} {(PendingComments.Count == 1 ? "comment" : "comments")} · {(OpenCheckCount == 0 ? "nothing open" : $"{OpenCheckCount} open")}");

    /// <summary>Rebuilds the checks, the groups and the Dossier's comments; cheap, and called whenever one of their inputs moves.</summary>
    internal void RefreshReviewPane()
    {
        if (_refreshingReview)
        {
            return;
        }

        _refreshingReview = true;
        try
        {
            Dossier.RefreshDossierDrafts();
            Dossier.RefreshDossierRead();
            BuildReviewChecks();
            BuildReviewGroups();
            OnPropertyChanged(nameof(OpenCheckCount));
            OnPropertyChanged(nameof(HasReviewChecks));
            OnPropertyChanged(nameof(ReviewFooterLabel));
            OnPropertyChanged(nameof(SuggestedVerdict));
            OnPropertyChanged(nameof(SuggestionText));
            OnPropertyChanged(nameof(SubmitButtonLabel));
        }
        finally
        {
            _refreshingReview = false;
        }
    }

    private void BuildReviewChecks()
    {
        List<ReviewCheckViewModel> checks = new();
        List<SliceViewModel> counted = Slices.All.Where(s => !s.IsMechanicalOnly).ToList();
        if (counted.Count > 0)
        {
            int done = counted.Count(s => s.IsReviewed);
            SliceViewModel? next = Slices.SliceOrder().FirstOrDefault(s => !s.IsReviewed && !s.IsMechanicalOnly);
            checks.Add(done == counted.Count
                ? new ReviewCheckViewModel(true, counted.Count == 1 ? "The slice is marked reviewed" : string.Create(CultureInfo.InvariantCulture, $"All {counted.Count} slices marked reviewed"))
                : new ReviewCheckViewModel(false, string.Create(CultureInfo.InvariantCulture, $"{done} of {counted.Count} slices marked reviewed"), next is null ? null : () => GoToSliceAsync(next)));
        }
        else if (Files.Count > 0)
        {
            int viewed = Files.Count(f => f.IsViewed);
            FileEntryViewModel? next = Files.FirstOrDefault(f => !f.IsViewed);
            checks.Add(viewed == Files.Count
                ? new ReviewCheckViewModel(true, string.Create(CultureInfo.InvariantCulture, $"All {Files.Count} files viewed"))
                : new ReviewCheckViewModel(false, string.Create(CultureInfo.InvariantCulture, $"{viewed} of {Files.Count} files viewed"), next is null ? null : () => GoToFileAsync(next)));
        }

        if (Slices.Flags.Count > 0)
        {
            List<FlagViewModel> silent = Slices.FlagOrder().Where(f => !PendingComments.Any(c => c.Path == f.Path && Math.Abs(c.Line - f.Line) <= 3)).ToList();
            checks.Add(silent.Count == 0
                ? new ReviewCheckViewModel(true, Slices.Flags.Count == 1 ? "The flag has a comment near it" : "Every flag has a comment near it")
                : new ReviewCheckViewModel(false, silent.Count == 1 ? "1 flag has no comment near it" : string.Create(CultureInfo.InvariantCulture, $"{silent.Count} flags have no comment near them"), () => Slices.SelectFlagAsync(silent[0])));
        }

        foreach (MemberCheck check in _memberChecks.Values.OrderBy(c => c.Path, StringComparer.Ordinal).ThenBy(c => c.Line))
        {
            bool commented = PendingComments.Any(c => c.Path == check.Path && c.Side == LineSide.Right && c.Line >= check.Line && c.Line <= check.EndLine);
            string callers = check.NotChanged == 1 ? "1 caller wasn't changed" : string.Create(CultureInfo.InvariantCulture, $"{check.NotChanged} callers weren't changed");
            checks.Add(commented
                ? new ReviewCheckViewModel(true, $"{check.Name}: {callers}, and a comment says so")
                : new ReviewCheckViewModel(false, $"{check.Name}: {callers}, and no comment says so", () => GoToMemberAsync(check)));
        }

        ReviewChecks.ReplaceWith(checks);
    }

    /// <summary>Comments grouped by the slice their file is in, in reading order; files in no slice last.</summary>
    private void BuildReviewGroups()
    {
        List<SliceViewModel> order = Slices.SliceOrder();
        List<ReviewDraftGroupViewModel> groups = PendingComments
            .Where(c => !(ViewerIsAuthor && c.Model.IsReply))
            .Select(c =>
            {
                int index = order.FindIndex(s => s.Files.Any(f => f.Path == c.Path));
                int position = index < 0 ? 0 : order[index].Files.FirstOrDefault(f => f.Path == c.Path)?.Position ?? 0;
                c.Quote = QuoteFor(c.Path, c.Side, c.Line);
                return (Comment: c, Slice: index, Position: position);
            })
            .GroupBy(x => x.Slice)
            .OrderBy(g => g.Key < 0 ? int.MaxValue : g.Key)
            .Select(g => new ReviewDraftGroupViewModel(
                g.Key < 0 ? (order.Count == 0 ? "Comments" : "Other files") : string.Create(CultureInfo.InvariantCulture, $"Slice {g.Key + 1} · {order[g.Key].Title}"),
                [.. g.OrderBy(x => x.Position).ThenBy(x => x.Comment.Path, StringComparer.Ordinal).ThenBy(x => x.Comment.Line).Select(x => x.Comment)]))
            .ToList();
        ReviewGroups.ReplaceWith(groups);
    }

    /// <summary>"+ var payload = …": the commented line from the loaded diff, with its sign; empty when the diff isn't loaded.</summary>
    private string QuoteFor(string path, LineSide side, int line)
    {
        if (!_diffCache.TryGetValue(DiffKey(path), out FileDiff? diff))
        {
            return "";
        }

        DiffLine? match = diff.Hunks.SelectMany(h => h.Lines).FirstOrDefault(l => side == LineSide.Right
            ? l.NewNumber == line && l.Kind != DiffLineKind.Removed
            : l.OldNumber == line && l.Kind != DiffLineKind.Added);
        if (match is null)
        {
            return "";
        }

        string sign = match.Kind switch { DiffLineKind.Added => "+ ", DiffLineKind.Removed => "− ", _ => "  " };
        return sign + match.Text.Trim();
    }

    private async Task GoToSliceAsync(SliceViewModel slice)
    {
        CloseSubmit();
        ShowTab(PullRequestTab.Files);
        await Slices.SelectSliceAsync(slice).ConfigureAwait(true);
    }

    private async Task GoToFileAsync(FileEntryViewModel file)
    {
        CloseSubmit();
        ShowTab(PullRequestTab.Files);
        await SelectFileAsync(file).ConfigureAwait(true);
    }

    private Task<bool> GoToMemberAsync(MemberCheck check)
    {
        CloseSubmit();
        return NavigateToAsync(new SymbolLocation { Path = check.Path, Side = CodeSide.Head, Line = check.Line, Column = check.Column, InChange = true });
    }

    // The submit dialog ---------------------------------------------------------------------------------------

    /// <summary>The submit dialog is open (Ctrl+Enter, or Submit… in the Review tab).</summary>
    [ObservableProperty]
    public partial bool IsSubmitOpen { get; private set; }

    /// <summary>Asks the view to put the keyboard in the dialog.</summary>
    public event EventHandler? SubmitOpened;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVerdictComment), nameof(IsVerdictApprove), nameof(IsVerdictRequestChanges), nameof(VerdictHeading))]
    public partial ReviewEvent SubmitVerdict { get; set; }

    public bool IsVerdictComment
    {
        get => SubmitVerdict == ReviewEvent.Comment;
        set
        {
            if (value)
            {
                SubmitVerdict = ReviewEvent.Comment;
            }
        }
    }

    public bool IsVerdictApprove
    {
        get => SubmitVerdict == ReviewEvent.Approve;
        set
        {
            if (value && CanApprove)
            {
                SubmitVerdict = ReviewEvent.Approve;
            }
        }
    }

    public bool IsVerdictRequestChanges
    {
        get => SubmitVerdict == ReviewEvent.RequestChanges;
        set
        {
            if (value && CanApprove)
            {
                SubmitVerdict = ReviewEvent.RequestChanges;
            }
        }
    }

    /// <summary>What the comments' labels point to. A suggestion only: the dialog starts on it and the reviewer chooses.</summary>
    public ReviewEvent SuggestedVerdict => !CanApprove ? ReviewEvent.Comment
        : PendingComments.Any(c => c.IsMustFix) ? ReviewEvent.RequestChanges
        : ReviewEvent.Comment;

    public string SuggestionText => !CanApprove ? "On your own pull request you can only comment."
        : PendingComments.Any(c => c.IsMustFix) ? "Suggested: Request changes, because a comment is marked Must fix. You choose."
        : PendingComments.Count > 0 ? "Suggested: Comment, because no comment is marked Must fix. You choose."
        : "No comments yet: Approve, or Comment with a summary. You choose.";

    public string VerdictHeading => SubmitVerdict switch
    {
        ReviewEvent.Approve => "Approving",
        ReviewEvent.RequestChanges => "Requesting changes",
        _ => "Commenting",
    };

    public string SubmitButtonLabel => PendingComments.Count switch
    {
        0 => "Submit review",
        1 => "Submit 1 comment",
        var n => string.Create(CultureInfo.InvariantCulture, $"Submit {n} comments"),
    };

    /// <summary>The summary as it will post, or empty.</summary>
    public string SummaryMarkdown => ReviewSummary.Trim();

    public bool HasSummary => SummaryMarkdown.Length > 0;

    /// <summary>Opens the dialog on <paramref name="verdict"/>, or on the suggested verdict.</summary>
    public void OpenSubmit(ReviewEvent? verdict = null)
    {
        if (!CanPost)
        {
            return;
        }

        RefreshReviewPane();
        SubmitVerdict = verdict is { } chosen && (chosen == ReviewEvent.Comment || CanApprove) ? chosen : SuggestedVerdict;
        SubmitError = null;
        HideHover();
        IsSubmitOpen = true;
        SubmitOpened?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    public void OpenSubmitDialog() => OpenSubmit();

    /// <summary>Keep drafting (Esc): closes the dialog; nothing is lost.</summary>
    [RelayCommand]
    public void CloseSubmit() => IsSubmitOpen = false;

    /// <summary>Submit in the dialog (Ctrl+Enter): posts the review with the chosen verdict. A failure keeps the dialog open.</summary>
    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public Task ConfirmSubmitAsync() => SubmitAsync(SubmitVerdict);

    /// <summary>Appends a Markdown list of the comments to the summary, grouped by label (Must fix first). The reviewer edits it.</summary>
    [RelayCommand]
    public void InsertCommentList()
    {
        if (PendingComments.Count == 0)
        {
            Toast = "No comments to list yet.";
            return;
        }

        StringBuilder list = new();
        foreach (PendingCommentViewModel comment in PendingComments.OrderBy(c => c.Label switch { ReviewLabel.MustFix => 0, ReviewLabel.Question => 1, ReviewLabel.None => 2, _ => 3 }))
        {
            list.Append("- ");
            if (comment.HasLabel)
            {
                list.Append("**").Append(comment.LabelText).Append("** · ");
            }

            list.Append('`').Append(comment.LocationLabel).Append("` ").Append(Shorten(comment.Headline, 80)).Append('\n');
        }

        string summary = ReviewSummary.TrimEnd();
        ReviewSummary = summary.Length == 0 ? list.ToString().TrimEnd() : summary + "\n\n" + list.ToString().TrimEnd();
    }

    private static string Shorten(string text, int max) => text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";

    // The keys --------------------------------------------------------------------------------------------------

    /// <summary>Every key, grouped (?); the pane keeps only the ones that work where the caret is.</summary>
    [ObservableProperty]
    public partial bool IsKeysOpen { get; set; }

    [RelayCommand]
    public void ToggleKeys() => IsKeysOpen = !IsKeysOpen;
}
