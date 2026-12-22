using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

public sealed partial class FeedbackViewModel
{
    public ObservableCollection<SinceChipViewModel> SinceChips { get; } = [];

    public ObservableCollection<TimelineStopViewModel> SinceTimeline { get; } = [];

    public ObservableCollection<SinceFileViewModel> SinceFiles { get; } = [];

    public ObservableCollection<FeedbackItemViewModel> SinceUntouched { get; } = [];

    public ObservableCollection<ChecklistItemViewModel> SinceChecklist { get; } = [];

    public ObservableCollection<QueuedReplyViewModel> QueuedReplies { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SinceTitle), nameof(SinceUntouchedTitle), nameof(SinceRerequestLabel), nameof(ChecklistTitle), nameof(HasSinceBase))]
    public partial SinceChipViewModel? SinceBase { get; private set; }

    public bool HasSinceBase => SinceBase is not null;

    public string SinceTitle => SinceBase is null ? "Nobody has reviewed yet"
        : SinceBase.Login == "" ? "Changes since your review" : $"Changes since {SinceBase.Login}'s review";

    [ObservableProperty]
    public partial string SinceRangeLabel { get; private set; } = "";

    [ObservableProperty]
    public partial string? SinceNote { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowsSinceEmpty))]
    public partial bool IsSinceLoading { get; private set; }

    public string SinceUntouchedTitle => SinceBase is null ? "" : SinceBase.Login == "" ? "Your comments with no change since" : $"{SinceBase.Login}'s comments with no change since";

    public bool HasSinceUntouched => SinceUntouched.Count > 0;

    public bool HasSinceFiles => SinceFiles.Count > 0;

    public bool ShowsSinceEmpty => !HasSinceFiles && !IsSinceLoading && HasSinceBase;

    /// <summary>Commits since the newest review, or null when nobody reviewed a known commit.</summary>
    private int? CommitsSinceNewestReview() =>
        FeedbackRules.PeopleReviews(_review.Timeline.Select(t => t.Model), _review.Author).LastOrDefault(r => r.CommitSha.Length > 0) is { } newest ? CommitsAfter(newest.CommitSha) : null;

    /// <summary>"3 new" for the rail: commits since the newest review (the tooltip says so in full).</summary>
    public string SinceReviewCountLabel => CommitsSinceNewestReview() is { } n ? string.Create(CultureInfo.InvariantCulture, $"{n} new") : "";

    public string SinceReviewTip => CommitsSinceNewestReview() switch
    {
        null => "What changed since a review",
        1 => "1 commit since the newest review",
        var n => string.Create(CultureInfo.InvariantCulture, $"{n} commits since the newest review"),
    };

    [RelayCommand]
    public void SelectSinceChip(SinceChipViewModel? chip)
    {
        if (chip is null)
        {
            return;
        }

        foreach (SinceChipViewModel other in SinceChips)
        {
            other.IsSelected = other == chip;
        }

        SinceBase = chip;
        BuildSinceChecklist();
        _ = LoadSinceAsync();
    }

    /// <summary>The palette's "changes since X's review" (the viewer's own login for "since my review").</summary>
    public void ShowSinceReview(string login)
    {
        if (!IsFeedbackMode)
        {
            OpenFeedback(null, chosen: true);
        }

        BuildSinceChrome();
        bool mine = FeedbackRules.SameLogin(login, _review.ViewerLogin);
        SinceChipViewModel? chip = SinceChips.FirstOrDefault(c => mine ? c.Login == "" : FeedbackRules.SameLogin(c.Login, login)) ?? SinceChips.FirstOrDefault();
        FeedbackPage = FeedbackPage.SinceReview;
        SelectSinceChip(chip);
    }

    /// <summary>Who the since page can compare from: each reviewer's latest review, the viewer's own first.</summary>
    public IReadOnlyList<(string Login, string Sha)> SinceBases()
    {
        List<(string, string)> bases = new();
        List<TimelineItem> reviews = _review.Timeline.Select(t => t.Model).Where(t => t.Kind == TimelineItemKind.Review && !FeedbackRules.SameLogin(t.Author, _review.Author))
            .OrderBy(t => t.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue).ToList();
        // People first, newest review first; bots after them.
        foreach (string login in reviews.Select(r => r.Author).Distinct(StringComparer.OrdinalIgnoreCase).Reverse().OrderBy(FeedbackRules.IsBot))
        {
            string sha = reviews.Last(r => FeedbackRules.SameLogin(r.Author, login)).CommitSha;
            if (sha.Length == 0)
            {
                // No commit on the review: the newest commit their comments were written on.
                sha = _feedbackItems.Where(i => FeedbackRules.SameLogin(i.Reviewer, login)).OrderBy(WrittenAt).LastOrDefault()?.Model.OriginalCommitSha ?? "";
            }

            if (sha.Length > 0)
            {
                bases.Add((login, sha));
            }
        }

        // The viewer's own review leads ("Since my review").
        int mine = bases.FindIndex(b => FeedbackRules.SameLogin(b.Item1, _review.ViewerLogin));
        if (mine > 0)
        {
            (string, string) own = bases[mine];
            bases.RemoveAt(mine);
            bases.Insert(0, own);
        }

        return bases;
    }

    /// <summary>The chips, the timeline strip and the right panel: everything on the page that doesn't need git.</summary>
    private void BuildSinceChrome()
    {
        IReadOnlyList<(string Login, string Sha)> bases = SinceBases();
        SinceChipViewModel? selected = SinceBase;
        List<SinceChipViewModel> chips = bases.Select(b => FeedbackRules.SameLogin(b.Login, _review.ViewerLogin)
            ? new SinceChipViewModel("", "Since my review", b.Sha)
            : new SinceChipViewModel(b.Login, b.Login, b.Sha)).ToList();
        if (chips.Select(c => (c.Login, c.BaseSha)).SequenceEqual(SinceChips.Select(c => (c.Login, c.BaseSha))))
        {
            chips = [.. SinceChips];
        }
        else
        {
            SinceChips.ReplaceWith(chips);
        }

        // The author starts on whoever holds the pull request back; anyone else on their own review.
        SinceChipViewModel? keep = selected is null ? null : chips.FirstOrDefault(c => c.Login == selected.Login);
        keep ??= chips.FirstOrDefault(c => c.Login == "")
                 ?? chips.FirstOrDefault(c => VerdictOf(c.Login) == ReviewVerdict.ChangesRequested)
                 ?? chips.FirstOrDefault();
        foreach (SinceChipViewModel chip in chips)
        {
            chip.IsSelected = chip == keep;
        }

        if (SinceBase != keep)
        {
            SinceBase = keep;
        }

        BuildSinceTimeline();
        BuildSinceChecklist();
    }

    private void BuildSinceTimeline()
    {
        List<(DateTimeOffset At, TimelineStopViewModel Stop)> stops = new();
        List<CommitViewModel> commits = _review.Commits.ToList();
        List<TimelineItem> reviews = _review.Timeline.Where(t => t.IsReview && !FeedbackRules.SameLogin(t.Author, _review.Author)).Select(t => t.Model)
            .OrderBy(t => t.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue).ToList();
        List<CommitViewModel> run = new();
        void Flush()
        {
            if (run.Count == 0)
            {
                return;
            }

            bool opened = stops.Count == 0 && run[0].Index == 0;
            string title = opened ? "Opened" : run.Count == 1 ? "Pushed" : string.Create(CultureInfo.InvariantCulture, $"{run.Count} pushes");
            stops.Add((run[^1].Model.AuthoredAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue, new TimelineStopViewModel(title, (opened ? run[0] : run[^1]).ShortSha, "commit")));
            if (opened && run.Count > 1)
            {
                stops.Add((run[^1].Model.AuthoredAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue,
                    new TimelineStopViewModel(run.Count == 2 ? "Pushed" : string.Create(CultureInfo.InvariantCulture, $"{run.Count - 1} pushes"), run[^1].ShortSha, "commit")));
            }

            run.Clear();
        }

        int reviewIndex = 0;
        foreach (CommitViewModel commit in commits)
        {
            DateTimeOffset at = commit.Model.AuthoredAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue;
            while (reviewIndex < reviews.Count && (reviews[reviewIndex].CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue) < at)
            {
                Flush();
                stops.Add(ReviewStop(reviews[reviewIndex++]));
            }

            run.Add(commit);
        }

        Flush();
        while (reviewIndex < reviews.Count)
        {
            stops.Add(ReviewStop(reviews[reviewIndex++]));
        }

        List<TimelineStopViewModel> list = stops.Select(s => s.Stop).ToList();
        list.Add(new TimelineStopViewModel("Now", "head", "now"));
        SinceTimeline.ReplaceWith(list);

        (DateTimeOffset, TimelineStopViewModel) ReviewStop(TimelineItem review)
        {
            DateTimeOffset at = review.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue;
            (string what, string kind) = review.Verdict switch
            {
                ReviewVerdict.Approved => (" approved", "approved"),
                ReviewVerdict.ChangesRequested => (": changes", "changes"),
                _ => (" commented", "comment"),
            };
            string who = FeedbackRules.IsBot(review.Author) ? review.Author[..^"[bot]".Length] : review.Author;
            return (at, new TimelineStopViewModel(who + what, InboxItemViewModel.Age(at, _review.Now).Replace(" ago", "", StringComparison.Ordinal), kind));
        }
    }

    /// <summary>The reviewer's open threads: which are ready to go back to them, and which aren't.</summary>
    private void BuildSinceChecklist()
    {
        string? login = SinceBase is { Login: "" } ? _review.ViewerLogin : SinceBase?.Login;
        List<FeedbackItemViewModel> items = login is null ? [] : _feedbackItems.Where(i => !i.IsResolved && FeedbackRules.SameLogin(i.Reviewer, login)).OrderBy(i => LabelOrder(i)).ThenBy(WrittenAt).ToList();
        SinceChecklist.ReplaceWith(items.Select(i =>
            i.IsReplyQueued ? new ChecklistItemViewModel(i, "✓", "ok", i.IsChanged ? "changed, reply queued" : "reply queued")
            : i.State == FeedbackState.WaitingOnReviewer ? new ChecklistItemViewModel(i, "✓", "ok", RepliedLabel(i))
            : i.IsChanged ? new ChecklistItemViewModel(i, "–", "none", "changed, no reply yet")
            : new ChecklistItemViewModel(i, "✗", "crit", "untouched, no reply")));
        int mustFix = items.Count(i => i.IsMustFix && i.State == FeedbackState.WaitingOnAuthor);
        SinceMustFixWarning = mustFix == 0 || login is null ? null
            : string.Create(CultureInfo.InvariantCulture, $"{(mustFix == 1 ? "1 Must fix is" : $"{mustFix} Must fix comments are")} still open. You can still post, but {login} will probably come back to {(mustFix == 1 ? "it" : "them")}.");
        OnPropertyChanged(nameof(SinceRerequestLabel));
        OnPropertyChanged(nameof(ChecklistTitle));
    }

    private string RepliedLabel(FeedbackItemViewModel item) =>
        item.Model.Comments.LastOrDefault(c => !c.IsPending)?.CreatedAt is { } at ? "replied " + InboxItemViewModel.Age(at.ToDateTimeOffset(), _review.Now) : "replied";

    public string ChecklistTitle => SinceBase is null ? ""
        : SinceBase.Login == "" ? "Your comments"
        : _review.ViewerIsAuthor ? $"Before you re-request {SinceBase.Login}"
        : $"Where {SinceBase.Login}'s comments stand";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSinceMustFixWarning))]
    public partial string? SinceMustFixWarning { get; private set; }

    public bool HasSinceMustFixWarning => SinceMustFixWarning is not null;

    /// <summary>"Post 2 replies and re-request priya-n".</summary>
    public string SinceRerequestLabel => SinceBase is { Login.Length: > 0 } chip
        ? $"Post {RepliesWord(QueuedReplyCount)} and re-request {chip.Login}"
        : $"Post {RepliesWord(QueuedReplyCount)}";

    internal static string RepliesWord(int n) => n == 1 ? "1 reply" : string.Create(CultureInfo.InvariantCulture, $"{n} replies");

    /// <summary>Loads the files changed from the chosen base to the head, with the reviewer's threads pinned in them.</summary>
    public async Task LoadSinceAsync()
    {
        if (SinceBase is not { } chip || _review.IsLocal)
        {
            SinceFiles.Clear();
            SinceUntouched.Clear();
            OnPropertyChanged(nameof(HasSinceFiles));
            OnPropertyChanged(nameof(HasSinceUntouched));
            return;
        }

        int version = ++_sinceVersion;
        string login = chip.Login == "" ? _review.ViewerLogin : chip.Login;
        string head = _review.HeadSha.Length > 0 ? _review.HeadSha : _review.Details?.HeadSha ?? "";
        IsSinceLoading = true;
        try
        {
            CommitRange range = new() { FromSha = chip.BaseSha, ToSha = head };
            DiffRange diffRange = await _source.GetDiffRangeAsync(new GetDiffRangeRequest { PullRequest = _review.Ref, Range = range }, _lifetime).ConfigureAwait(true);
            List<SinceFileViewModel> files = new();
            List<FeedbackItemViewModel> theirs = _feedbackItems.Where(i => !i.IsResolved && FeedbackRules.SameLogin(i.Reviewer, login)).ToList();
            HashSet<string> placed = new(StringComparer.Ordinal);
            int added = 0, removed = 0;
            foreach (ChangedFileSummary summary in diffRange.Files.Where(f => !f.IsMechanical))
            {
                FileDiff diff = await _source.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = _review.Ref, Path = summary.Path, Range = range }, _lifetime).ConfigureAwait(true);
                if (version != _sinceVersion)
                {
                    return;
                }

                List<SinceRowViewModel> rows = new();
                List<FeedbackItemViewModel> inFile = theirs.Where(i => i.Path == summary.Path).ToList();
                int fileAdded = 0, fileRemoved = 0;
                foreach (DiffHunk hunk in diff.Hunks)
                {
                    if (rows.Count > 0)
                    {
                        rows.Add(SinceRowViewModel.Gap());
                    }

                    foreach (DiffLine line in hunk.Lines)
                    {
                        rows.Add(SinceRowViewModel.For(line));
                        fileAdded += line.Kind == DiffLineKind.Added ? 1 : 0;
                        fileRemoved += line.Kind == DiffLineKind.Removed ? 1 : 0;
                        if (line.Kind == DiffLineKind.Removed)
                        {
                            continue;
                        }

                        foreach (FeedbackItemViewModel item in inFile.Where(i => i.Model.Line == line.NewNumber && placed.Add(i.Id)))
                        {
                            rows.Add(SinceRowViewModel.For(item));
                        }
                    }
                }

                // Their threads in this file away from the changed lines still belong to it.
                foreach (FeedbackItemViewModel item in inFile.Where(i => placed.Add(i.Id)).OrderBy(i => i.Line))
                {
                    rows.Add(SinceRowViewModel.For(item));
                }

                added += fileAdded;
                removed += fileRemoved;
                files.Add(new SinceFileViewModel(summary.Path, fileAdded, fileRemoved, rows));
            }

            if (version != _sinceVersion)
            {
                return;
            }

            SinceFiles.ReplaceWith(files);
            SinceUntouched.ReplaceWith(theirs.Where(i => !placed.Contains(i.Id)).OrderBy(i => LabelOrder(i)).ThenBy(WrittenAt));
            SinceRangeLabel = string.Create(CultureInfo.InvariantCulture,
                $"{CommitSha.Abbreviate(chip.BaseSha)} → {CommitSha.Abbreviate(head)} · {files.Count} {(files.Count == 1 ? "file" : "files")} · +{added} −{removed}");
            SinceNote = diffRange.Note.Length > 0 ? diffRange.Note : null;
        }
        catch (RpcException) when (version != _sinceVersion)
        {
            // Another base is on screen by now.
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Cancelled)
        {
            // What is up belongs to the base chosen before.
            SinceFiles.Clear();
            SinceUntouched.Clear();
            SinceRangeLabel = "";
            SinceNote = $"Couldn't compare: {ex.Status.Detail}";
        }
        catch (OperationCanceledException)
        {
        }
        finally
        {
            if (version == _sinceVersion)
            {
                IsSinceLoading = false;
                OnPropertyChanged(nameof(HasSinceFiles));
                OnPropertyChanged(nameof(HasSinceUntouched));
                OnPropertyChanged(nameof(ShowsSinceEmpty));
            }
        }
    }
}
