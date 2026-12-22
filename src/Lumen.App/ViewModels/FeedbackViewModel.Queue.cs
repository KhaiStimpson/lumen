using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Lumen.Contracts;
using Lumen.Domain.Display;

namespace Lumen.App.ViewModels;

public sealed partial class FeedbackViewModel
{
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsGroupByState), nameof(IsGroupByReviewer), nameof(IsGroupByFile))]
    public partial FeedbackGrouping FeedbackGrouping { get; set; }

    public bool IsGroupByState => FeedbackGrouping == FeedbackGrouping.State;

    public bool IsGroupByReviewer => FeedbackGrouping == FeedbackGrouping.Reviewer;

    public bool IsGroupByFile => FeedbackGrouping == FeedbackGrouping.File;

    [RelayCommand]
    public void GroupFeedback(FeedbackGrouping grouping) => FeedbackGrouping = grouping;

    partial void OnFeedbackGroupingChanged(FeedbackGrouping value) => RefreshFeedback();

    /// <summary>Free text over the comments, plus reviewer:, label: and file: tokens.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFeedbackFilter))]
    public partial string FeedbackFilterText { get; set; } = "";

    public bool HasFeedbackFilter => FeedbackFilterText.Trim().Length > 0;

    partial void OnFeedbackFilterTextChanged(string value) => RefreshFeedback();

    [RelayCommand]
    public void ClearFeedbackFilter() => FeedbackFilterText = "";

    /// <summary>A reviewer in the rail: the By reviewer grouping, scrolled to them.</summary>
    [RelayCommand]
    public void ShowReviewerFeedback(FeedbackReviewerViewModel? reviewer)
    {
        if (reviewer is null)
        {
            return;
        }

        FeedbackPage = FeedbackPage.Comments;
        FeedbackGrouping = FeedbackGrouping.Reviewer;
        string? key = reviewer.IsBot ? FeedbackGroups.FirstOrDefault(g => FeedbackRules.IsBot(g.Title))?.Key : ReviewerKey(reviewer.Login);
        if (key is not null)
        {
            if (FeedbackGroups.FirstOrDefault(g => g.Key == key) is { IsCollapsed: true } group)
            {
                group.IsCollapsed = false;
            }

            SelectFeedback(FeedbackGroups.FirstOrDefault(g => g.Key == key) is { Items.Count: > 0 } found ? found.Items[0] : SelectedFeedback);
            FeedbackRevealRequested?.Invoke(this, key);
        }
    }

    public ObservableCollection<FeedbackGroupViewModel> FeedbackGroups { get; } = [];

    public ObservableCollection<FeedbackReviewerViewModel> FeedbackReviewers { get; } = [];

    /// <summary>Every thread in the queue (drafts that are only the viewer's own left out), before the filter.</summary>
    public IReadOnlyList<FeedbackItemViewModel> FeedbackItems => _feedbackItems;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFeedback), nameof(FeedbackPositionLabel), nameof(FeedbackPrimaryLabel), nameof(CanResolveSelected),
        nameof(SelectedQueuedReply), nameof(HasSelectedQueuedReply), nameof(ShowsFeedbackReplyBox), nameof(ShowsQueueReply))]
    public partial FeedbackItemViewModel? SelectedFeedback { get; private set; }

    public bool HasSelectedFeedback => SelectedFeedback is not null;

    /// <summary>Comments waiting on the author: the switch's count.</summary>
    public int FeedbackCount => _feedbackItems.Count(i => i.State == FeedbackState.WaitingOnAuthor);

    public string FeedbackCountLabel => FeedbackCount.ToString(CultureInfo.InvariantCulture);

    /// <summary>Red when they're waiting on the viewer (their own pull request), grey when on someone else.</summary>
    public bool FeedbackCountNeedsYou => _review.ViewerIsAuthor && FeedbackCount > 0;

    public string FeedbackSwitchTip => _review.ViewerIsAuthor
        ? string.Create(CultureInfo.InvariantCulture, $"Review comments: {FeedbackCount} need you (Shift+F)")
        : string.Create(CultureInfo.InvariantCulture, $"Review comments: {FeedbackCount} waiting on {_review.Author} (Shift+F)");

    /// <summary>"1 of 4 needing you" over the inspector.</summary>
    public string FeedbackPositionLabel
    {
        get
        {
            if (SelectedFeedback is not { } selected)
            {
                return "";
            }

            List<FeedbackItemViewModel> peers = VisibleFeedback().Where(i => i.State == selected.State).ToList();
            int index = peers.IndexOf(selected) + 1;
            string what = selected.State switch
            {
                FeedbackState.WaitingOnAuthor => _review.ViewerIsAuthor ? "needing you" : $"waiting on {_review.Author}",
                FeedbackState.WaitingOnReviewer => "waiting on reviewers",
                _ => "resolved",
            };
            return string.Create(CultureInfo.InvariantCulture, $"{index} of {peers.Count} {what}");
        }
    }

    public bool HasFeedback => _feedbackItems.Count > 0;

    public string FeedbackEmptyText => !HasFeedback
        ? _review.Timeline.Any(t => t.IsReview) ? "Reviews, but no line comments. The Conversation has what they said." : "No reviews yet."
        : "Nothing matches the filter.";

    public bool ShowFeedbackEmpty => FeedbackGroups.All(g => g.IsEmpty);

    /// <summary>Rebuilds the queue, its groups, counts and the readiness bar. Cheap; called whenever an input moves.</summary>
    internal void RefreshFeedback()
    {
        if (_refreshingFeedback || _review.IsLocal)
        {
            return;
        }

        _refreshingFeedback = true;
        try
        {
            string author = _review.Author;
            string viewer = _review.ViewerLogin;
            DateTimeOffset now = _review.Now;
            _feedbackItems = [.. _review.Threads.Where(t => !FeedbackRules.IsDraftOnly(t.Model)).Select(t => ItemFor(t, author, viewer, now))];
            foreach (ThreadViewModel thread in _review.Threads)
            {
                FeedbackItemViewModel? item = _feedbackItems.FirstOrDefault(i => i.Id == thread.Id);
                thread.FeedbackStateText = item is null || item.IsResolved ? "" : item.State switch
                {
                    FeedbackState.WaitingOnAuthor => _review.ViewerIsAuthor ? "Needs you" : "Waiting on the author",
                    _ => item.IsReplyQueued ? "Reply queued" : "Waiting on reviewer",
                };
                thread.FeedbackHint = item is { LooksAddressed: true } ? "looks addressed" : "";
                thread.FeedbackNeedsYou = item is { State: FeedbackState.WaitingOnAuthor } && _review.ViewerIsAuthor;
            }

            _reviewerModels = _review.Details is { } details ? [.. details.Reviewers] : _reviewerModels;
            BuildFeedbackGroups();
            BuildFeedbackReviewers();
            BuildSinceChrome();
            BuildReplies();
            OnPropertyChanged(nameof(FeedbackItems));
            OnPropertyChanged(nameof(FeedbackCount));
            OnPropertyChanged(nameof(FeedbackCountLabel));
            OnPropertyChanged(nameof(FeedbackCountNeedsYou));
            OnPropertyChanged(nameof(FeedbackSwitchTip));
            OnPropertyChanged(nameof(HasFeedback));
            OnPropertyChanged(nameof(FeedbackEmptyText));
            OnPropertyChanged(nameof(ShowFeedbackEmpty));
            OnPropertyChanged(nameof(HasFeedbackMode));
            OnPropertyChanged(nameof(ReadinessVerdict));
            OnPropertyChanged(nameof(ReadinessDetail));
            OnPropertyChanged(nameof(ReadinessIsBlocked));
            OnPropertyChanged(nameof(ReadinessIsApproved));
            OnPropertyChanged(nameof(ReadinessIsNeutral));
            OnPropertyChanged(nameof(ViewerReviewNote));
            OnPropertyChanged(nameof(HasViewerReviewNote));
            OnPropertyChanged(nameof(ChecksSummaryLabel));
            OnPropertyChanged(nameof(CanRerequest));
            OnPropertyChanged(nameof(RerequestCandidates));
            OnPropertyChanged(nameof(ShowAlreadyReviewed));
            OnPropertyChanged(nameof(AlreadyReviewedTitle));
            OnPropertyChanged(nameof(AlreadyReviewedText));
            OnPropertyChanged(nameof(ReviewTabTitle));
            OnPropertyChanged(nameof(IsRepliesTab));
            OnPropertyChanged(nameof(IsVerdictReviewTab));
            OnPropertyChanged(nameof(ShowsCommentsSection));
            OnPropertyChanged(nameof(SinceReviewCountLabel));
            OnPropertyChanged(nameof(SinceReviewTip));
        }
        finally
        {
            _refreshingFeedback = false;
        }
    }

    private FeedbackItemViewModel ItemFor(ThreadViewModel thread, string author, string viewer, DateTimeOffset now)
    {
        bool queued = _review.ViewerIsAuthor && !thread.IsResolved
                     && (FeedbackRules.HasQueuedReply(thread.Model, author) || _review.PendingComments.Any(c => c.Model.IsReply && c.Model.ThreadId == thread.Id));
        FeedbackState state = queued ? FeedbackState.WaitingOnReviewer : FeedbackRules.StateOf(thread.Model, author);
        return new FeedbackItemViewModel(thread, state, _threadChanges.GetValueOrDefault(thread.Id), author, viewer, queued, queued && _resolveIntents.Contains(thread.Id), now);
    }

    private static int LabelOrder(FeedbackItemViewModel item) => item.IsBot ? 4 : item.Label switch
    {
        ReviewLabel.MustFix => 0,
        ReviewLabel.Question => 1,
        ReviewLabel.None => 2,
        _ => 3,
    };

    private static DateTimeOffset WrittenAt(FeedbackItemViewModel item) =>
        item.Model.Comments.FirstOrDefault()?.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue;

    private static string ReviewerKey(string login) => "reviewer:" + login.ToLowerInvariant();

    private bool Collapsed(string key, bool byDefault) => _groupCollapsed.TryGetValue(key, out bool chosen) ? chosen : byDefault;

    private void BuildFeedbackGroups()
    {
        FeedbackFilter filter = FeedbackFilter.Parse(FeedbackFilterText);
        List<FeedbackItemViewModel> shown = _feedbackItems.Where(i => filter.Matches(i.Model)).ToList();
        List<FeedbackGroupViewModel> groups = FeedbackGrouping switch
        {
            FeedbackGrouping.Reviewer => ReviewerGroups(shown),
            FeedbackGrouping.File => FileGroups(shown),
            _ => StateGroups(shown),
        };

        foreach (FeedbackGroupViewModel old in FeedbackGroups)
        {
            old.PropertyChanged -= OnGroupChanged;
        }

        foreach (FeedbackGroupViewModel group in groups)
        {
            group.IsResolvedShown = _resolvedShown.Contains(group.Key);
            group.PropertyChanged += OnGroupChanged;
        }

        FeedbackGroups.ReplaceWith(groups);
        FeedbackItemViewModel? keep = SelectedFeedback is { } selected ? shown.FirstOrDefault(i => i.Id == selected.Id) : null;
        SelectFeedback(keep is not null && VisibleFeedback().Contains(keep) ? keep
            : VisibleFeedback().FirstOrDefault(i => i.State == FeedbackState.WaitingOnAuthor) ?? VisibleFeedback().FirstOrDefault());
    }

    private void OnGroupChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is not FeedbackGroupViewModel group)
        {
            return;
        }

        if (e.PropertyName == nameof(FeedbackGroupViewModel.IsCollapsed))
        {
            _groupCollapsed[group.Key] = group.IsCollapsed;
        }
        else if (e.PropertyName == nameof(FeedbackGroupViewModel.IsResolvedShown))
        {
            _ = group.IsResolvedShown ? _resolvedShown.Add(group.Key) : _resolvedShown.Remove(group.Key);
        }
    }

    private List<FeedbackGroupViewModel> StateGroups(List<FeedbackItemViewModel> shown)
    {
        IEnumerable<FeedbackItemViewModel> In(FeedbackState state) => shown.Where(i => i.State == state).OrderBy(LabelOrder).ThenBy(WrittenAt);
        FeedbackGroupViewModel waiting = new("state:author", _review.ViewerIsAuthor ? "Needs you" : "Waiting on the author", [.. In(FeedbackState.WaitingOnAuthor)],
            Collapsed("state:author", false))
        { Hint = _review.ViewerIsAuthor ? "J / K to move" : "a reviewer has the last word" };
        FeedbackGroupViewModel reviewer = new("state:reviewer", "Waiting on reviewer", [.. In(FeedbackState.WaitingOnReviewer)], Collapsed("state:reviewer", false))
        { Hint = _review.ViewerIsAuthor ? "you replied last" : "the author replied last" };
        FeedbackGroupViewModel resolved = new("state:resolved", "Resolved", [.. In(FeedbackState.Resolved)], Collapsed("state:resolved", true));
        return [waiting, reviewer, resolved];
    }

    private List<FeedbackGroupViewModel> ReviewerGroups(List<FeedbackItemViewModel> shown)
    {
        List<TimelineItem> reviews = _review.Timeline.Select(t => t.Model).Where(t => t.Kind == TimelineItemKind.Review && !FeedbackRules.SameLogin(t.Author, _review.Author)).ToList();
        List<string> logins = reviews.Select(r => r.Author).Concat(shown.Select(i => i.Reviewer)).Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<FeedbackGroupViewModel> groups = new();
        foreach (string login in logins)
        {
            List<FeedbackItemViewModel> theirs = shown.Where(i => FeedbackRules.SameLogin(i.Reviewer, login)).OrderBy(WrittenAt).ToList();
            List<FeedbackItemViewModel> all = _feedbackItems.Where(i => FeedbackRules.SameLogin(i.Reviewer, login)).ToList();
            if (theirs.Count == 0 && (HasFeedbackFilter || all.Count > 0))
            {
                continue;
            }

            List<FeedbackItemViewModel> open = theirs.Where(i => !i.IsResolved).ToList();
            for (int n = 0; n < open.Count; n++)
            {
                open[n].Number = n + 1;
            }

            List<TimelineItem> mine = reviews.Where(r => FeedbackRules.SameLogin(r.Author, login)).OrderBy(r => r.CreatedAt?.ToDateTimeOffset()).ToList();
            TimelineItem? latest = mine.LastOrDefault();
            ReviewVerdict? verdict = VerdictOf(login) ?? latest?.Verdict;
            int settled = all.Count(i => i.State != FeedbackState.WaitingOnAuthor);
            bool isBot = FeedbackRules.IsBot(login);
            string key = ReviewerKey(login);
            groups.Add(new FeedbackGroupViewModel(key, login, open, Collapsed(key, isBot && settled == all.Count))
            {
                IsReviewer = true,
                VerdictText = verdict switch
                {
                    ReviewVerdict.Approved => "Approved",
                    ReviewVerdict.ChangesRequested => "Changes requested",
                    ReviewVerdict.Dismissed => "Dismissed",
                    ReviewVerdict.Commented => "Commented",
                    _ => "",
                },
                IsApproved = verdict == ReviewVerdict.Approved,
                IsChangesRequested = verdict == ReviewVerdict.ChangesRequested,
                Body = mine.LastOrDefault(r => r.Body.Trim().Length > 0)?.Body ?? "",
                Meta = ReviewMeta(latest, all.Count, isBot && settled == all.Count),
                SettledLabel = all.Count == 0 ? "no line comments" : string.Create(CultureInfo.InvariantCulture, $"{settled} of {all.Count} settled"),
                ResolvedItems = [.. theirs.Where(i => i.IsResolved)],
            });
        }

        // Whoever holds the pull request back first, then the rest by when they reviewed; bots last.
        return [.. groups.OrderBy(g => FeedbackRules.IsBot(g.Title)).ThenBy(g => g.IsChangesRequested ? 0 : 1)
            .ThenBy(g => reviews.LastOrDefault(r => FeedbackRules.SameLogin(r.Author, g.Title))?.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MaxValue)];
    }

    /// <summary>"2h ago · reviewed 3f2a1c0 · 3 commits behind head".</summary>
    private string ReviewMeta(TimelineItem? review, int comments, bool allSettledBot)
    {
        if (review is null)
        {
            return "no review submitted";
        }

        List<string> parts = new() { InboxItemViewModel.Age(review.CreatedAt?.ToDateTimeOffset() ?? _review.Now, _review.Now) };
        if (allSettledBot)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{comments} {(comments == 1 ? "comment" : "comments")}, all settled"));
            return string.Join(" · ", parts);
        }

        if (review.CommitSha.Length > 0)
        {
            int? behind = CommitsAfter(review.CommitSha);
            parts.Add($"reviewed {CommitSha.Abbreviate(review.CommitSha)}");
            parts.Add(behind switch
            {
                null => "",
                0 => "at head",
                1 => "1 commit behind head",
                var n => string.Create(CultureInfo.InvariantCulture, $"{n} commits behind head"),
            });
        }

        return string.Join(" · ", parts.Where(p => p.Length > 0));
    }

    /// <summary>How many of the pull request's commits came after <paramref name="sha"/>; null when it isn't one of them.</summary>
    private int? CommitsAfter(string sha)
    {
        int index = _review.Commits.ToList().FindIndex(c => c.Model.Sha == sha || (sha.Length >= 7 && c.Model.Sha.StartsWith(sha, StringComparison.Ordinal)));
        return index < 0 ? null : _review.Commits.Count - index - 1;
    }

    private List<FeedbackGroupViewModel> FileGroups(List<FeedbackItemViewModel> shown)
    {
        Dictionary<string, int> order = _review.Files.Select((f, i) => (f.Path, i)).ToDictionary(x => x.Path, x => x.i, StringComparer.Ordinal);
        return [.. shown.GroupBy(i => i.Path, StringComparer.Ordinal)
            .OrderBy(g => order.GetValueOrDefault(g.Key, int.MaxValue)).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => new FeedbackGroupViewModel("file:" + g.Key, g.Key, [.. g.Where(i => !i.IsResolved).OrderBy(i => i.Line)], Collapsed("file:" + g.Key, false))
            {
                ResolvedItems = [.. g.Where(i => i.IsResolved).OrderBy(i => i.Line)],
            })];
    }

    private ReviewVerdict? VerdictOf(string login) =>
        _reviewerModels.FirstOrDefault(r => FeedbackRules.SameLogin(r.Login, login)) is { HasVerdict: true } reviewer ? reviewer.Verdict : null;

    private void BuildFeedbackReviewers()
    {
        List<FeedbackReviewerViewModel> people = new();
        IEnumerable<string> logins = _reviewerModels.Select(r => r.Login)
            .Concat(_review.Timeline.Where(t => t.IsReview).Select(t => t.Author))
            .Concat(_feedbackItems.Select(i => i.Reviewer))
            .Where(l => l.Length > 0 && !FeedbackRules.SameLogin(l, _review.Author))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string login in logins.Where(l => !FeedbackRules.IsBot(l)))
        {
            Reviewer? model = _reviewerModels.FirstOrDefault(r => FeedbackRules.SameLogin(r.Login, login));
            TimelineItem? reviewed = _review.Timeline.LastOrDefault(t => t.IsReview && FeedbackRules.SameLogin(t.Author, login))?.Model;
            ReviewVerdict? verdict = model is { HasVerdict: true } ? model.Verdict : reviewed?.Verdict;
            int open = _feedbackItems.Count(i => FeedbackRules.SameLogin(i.Reviewer, login) && i.State == FeedbackState.WaitingOnAuthor);
            bool commented = reviewed is not null || _feedbackItems.Any(i => FeedbackRules.SameLogin(i.Reviewer, login));
            people.Add(new FeedbackReviewerViewModel(login, verdict, model?.IsRequested == true, open, isBot: false) { HasFeedback = commented });
        }

        List<FeedbackItemViewModel> bots = _feedbackItems.Where(i => i.IsBot).ToList();
        List<Reviewer> botReviews = _reviewerModels.Where(r => FeedbackRules.IsBot(r.Login)).ToList();
        // The rail lists who said something; someone only asked to review has nothing to read yet.
        List<FeedbackReviewerViewModel> rail = people.Where(p => p.HasFeedback).OrderBy(p => p.IsChangesRequested ? 0 : 1).ToList();
        FeedbackReviewers.ReplaceWith(bots.Count > 0
            ? rail.Append(new FeedbackReviewerViewModel("Bots", null, false, bots.Count(i => i.State == FeedbackState.WaitingOnAuthor), isBot: true))
            : rail);
        ReadinessReviewers.ReplaceWith(people.Where(p => p.VerdictText.Length > 0 && !FeedbackRules.SameLogin(p.Login, _review.ViewerLogin))
            .Concat(botReviews.Select(b => new FeedbackReviewerViewModel(b.Login, b.HasVerdict ? b.Verdict : null, b.IsRequested, 0, isBot: true))));
    }

    /// <summary>What J / K walk: the rows on screen, in order (collapsed groups skipped).</summary>
    public List<FeedbackItemViewModel> VisibleFeedback() =>
        [.. FeedbackGroups.Where(g => !g.IsCollapsed).SelectMany(g => g.IsResolvedShown ? g.Items.Concat(g.ResolvedItems) : g.Items)];

    [RelayCommand]
    public void SelectFeedback(FeedbackItemViewModel? item)
    {
        if (SelectedFeedback is { } previous && previous != item)
        {
            previous.IsSelected = false;
        }

        SelectedFeedback = item;
        if (item is null)
        {
            return;
        }

        item.IsSelected = true;

        // The author finishes the sentence: a changed line starts the reply with where it was fixed. Once per thread.
        if (item.SuggestedReply is { } start && item.Thread.ReplyDraft.Length == 0 && _prefilled.Add(item.Id))
        {
            item.Thread.ReplyDraft = start;
        }
    }

    /// <summary>J / K.</summary>
    public void MoveFeedback(int direction)
    {
        List<FeedbackItemViewModel> visible = VisibleFeedback();
        if (visible.Count == 0)
        {
            return;
        }

        int index = SelectedFeedback is null ? -1 : visible.IndexOf(SelectedFeedback);
        FeedbackItemViewModel next = index < 0 ? visible[direction > 0 ? 0 : ^1] : visible[Math.Clamp(index + direction, 0, visible.Count - 1)];
        SelectFeedback(next);
        FeedbackRevealRequested?.Invoke(this, "selected");
    }

    /// <summary>Selects a thread, making sure it can be seen: the filter cleared and its group opened if they hid it.</summary>
    private void RevealFeedback(string threadId)
    {
        if (!VisibleFeedback().Any(i => i.Id == threadId) && FeedbackGroups.SelectMany(g => g.Items.Concat(g.ResolvedItems)).All(i => i.Id != threadId))
        {
            FeedbackFilterText = "";
        }

        if (FeedbackGroups.FirstOrDefault(g => g.Items.Concat(g.ResolvedItems).Any(i => i.Id == threadId)) is { } group)
        {
            group.IsCollapsed = false;
            if (group.ResolvedItems.Any(i => i.Id == threadId))
            {
                group.IsResolvedShown = true;
            }

            SelectFeedback(group.Items.Concat(group.ResolvedItems).First(i => i.Id == threadId));
            FeedbackRevealRequested?.Invoke(this, "selected");
        }
    }

    /// <summary>R: the reply box.</summary>
    public void FocusFeedbackReply()
    {
        if (SelectedFeedback is { Thread.CanReply: true })
        {
            FeedbackFocusRequested?.Invoke(this, "reply");
        }
    }

    public void FocusFeedbackFilter() => FeedbackFocusRequested?.Invoke(this, "filter");

    /// <summary>Enter, or "Open in diff" / "Open in Review": the comment's line in Review.</summary>
    [RelayCommand]
    public async Task OpenFeedbackInReviewAsync(FeedbackItemViewModel? item)
    {
        item ??= SelectedFeedback;
        if (item is null)
        {
            return;
        }

        _reviewPosition = null;
        SetMode(ReviewMode.Review, chosen: false);
        await _review.GoToThreadAsync(item.Thread).ConfigureAwait(true);
    }
}
