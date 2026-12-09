using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// Feedback: the pull request's second mode. Review comments collected into a queue, grouped by state, reviewer or
/// file, with what changed since each comment and a reply box. On the author's own pull request replies are queued in
/// their pending review and post together (with resolves and a re-request); for anyone else a reply posts at once,
/// unless they have a review in progress. Shift+F switches, and coming back to Review lands where the reader left.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private readonly HashSet<string> _resolveIntents = new(StringComparer.Ordinal);
    private readonly HashSet<string> _prefilled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _groupCollapsed = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ThreadChange> _threadChanges = new(StringComparer.Ordinal);
    private List<FeedbackItemViewModel> _feedbackItems = [];
    private List<Reviewer> _reviewerModels = [];
    private ReviewPosition? _reviewPosition;
    private bool _refreshingFeedback;
    private bool _initialModeApplied;
    private string _changesSignature = "";
    private int _changesVersion;
    private int _sinceVersion;

    /// <summary>Where the reader was in Review when they went to Feedback, so Shift+F brings them back there.</summary>
    private sealed record ReviewPosition(PullRequestTab Tab, bool FileList, string? SliceId, string? FilePath, NavigationPlace? Place);

    // The mode -------------------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFeedbackMode), nameof(IsReviewMode))]
    public partial ReviewMode Mode { get; private set; }

    public bool IsFeedbackMode => Mode == ReviewMode.Feedback;

    public bool IsReviewMode => Mode == ReviewMode.Review;

    /// <summary>Feedback exists for pull requests; a local branch has nobody's comments.</summary>
    public bool HasFeedbackMode => CanPost;

    /// <summary>Set by the window before Start: choose Review or Feedback when the details arrive (the inbox's open).</summary>
    public bool ChooseModeOnOpen { get; set; }

    /// <summary>The mode the reader last chose by hand for this pull request, if any.</summary>
    public ReviewMode? RememberedMode { get; set; }

    /// <summary>The reader has opened Feedback on this pull request before (the "Already reviewed" card stays away).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowAlreadyReviewed))]
    public partial bool FeedbackSeen { get; set; }

    /// <summary>A switch made by hand: the window remembers it for this pull request.</summary>
    public event EventHandler<ReviewMode>? ModeChosen;

    /// <summary>Feedback was shown for the first time on this pull request.</summary>
    public event EventHandler? FeedbackOpened;

    /// <summary>Asks the view to put the keyboard in a Feedback box: "reply" or "filter".</summary>
    public event EventHandler<string>? FeedbackFocusRequested;

    /// <summary>Asks the view to bring a group (by key) or the selected row into view.</summary>
    public event EventHandler<string>? FeedbackRevealRequested;

    private void SetMode(ReviewMode mode, bool chosen)
    {
        if (mode == ReviewMode.Feedback && !HasFeedbackMode)
        {
            return;
        }

        Mode = mode;
        if (chosen)
        {
            ModeChosen?.Invoke(this, mode);
        }

        if (mode == ReviewMode.Feedback && !FeedbackSeen)
        {
            FeedbackSeen = true;
            FeedbackOpened?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>The Review side of the switch: back where the reader left Review.</summary>
    [RelayCommand]
    public Task ShowReviewModeAsync() => IsFeedbackMode ? ReturnToReviewAsync(chosen: true) : Task.CompletedTask;

    /// <summary>The Feedback side of the switch, on the first comment waiting.</summary>
    [RelayCommand]
    public void ShowFeedbackMode()
    {
        if (!IsFeedbackMode)
        {
            OpenFeedback(null, chosen: true);
        }
    }

    /// <summary>
    /// Shift+F. From Review: Feedback, on the thread at the caret (or the current thread) when there is one, else the
    /// first comment waiting. From Feedback: back to Review at the slice, file and caret the reader left.
    /// </summary>
    public Task ToggleFeedbackAsync()
    {
        if (IsFeedbackMode)
        {
            return ReturnToReviewAsync(chosen: true);
        }

        OpenFeedback(ThreadAtCaret(), chosen: true);
        return Task.CompletedTask;
    }

    /// <summary>The thread the reader is on: the one at the caret's line, else the current one (N) in the shown file.</summary>
    private ThreadViewModel? ThreadAtCaret()
    {
        NavigationPlace? place = CurrentPlaceProvider?.Invoke();
        if (place is { IsSource: false, Line: > 0 } && Threads.FirstOrDefault(t => t.Path == place.Path && !t.IsPendingOnly && !t.IsOutdated
                && t.Side == place.Side && place.Line >= (t.Model.StartLine > 0 ? t.Model.StartLine : t.Model.Line) && place.Line <= t.Model.Line) is { } atCaret)
        {
            return atCaret;
        }

        return CurrentThread is { IsPendingOnly: false } current && current.Path == ShownPath ? current : null;
    }

    /// <summary>Opens Feedback, on <paramref name="thread"/> when given (the thread card's link), else the first comment waiting.</summary>
    public void OpenFeedback(ThreadViewModel? thread, bool chosen = true)
    {
        if (!HasFeedbackMode)
        {
            return;
        }

        if (IsReviewMode)
        {
            _reviewPosition = new ReviewPosition(Tab, ShowFileList, CurrentSlice?.Id, SelectedFile?.Path, CurrentPlace());
        }

        SetMode(ReviewMode.Feedback, chosen);
        FeedbackPage = FeedbackPage.Comments;
        RefreshFeedback();
        if (thread is not null && _feedbackItems.Any(i => i.Id == thread.Id))
        {
            RevealFeedback(thread.Id);
        }
        else if (SelectedFeedback is null || SelectedFeedback.State != FeedbackState.WaitingOnAuthor)
        {
            SelectFeedback(VisibleFeedback().FirstOrDefault(i => i.State == FeedbackState.WaitingOnAuthor) ?? VisibleFeedback().FirstOrDefault());
        }
    }

    /// <summary>The thread card's "Open in Feedback": that comment, selected.</summary>
    [RelayCommand]
    public void OpenFeedbackAt(ThreadViewModel? thread) => OpenFeedback(thread, chosen: true);

    /// <summary>Back to Review, at the tab, slice, file and place the reader left it.</summary>
    public async Task ReturnToReviewAsync(bool chosen)
    {
        SetMode(ReviewMode.Review, chosen);
        if (_reviewPosition is not { } position)
        {
            return;
        }

        _reviewPosition = null;
        ShowFileList = position.FileList;
        Tab = position.Tab;
        if (position.SliceId is { } sliceId && CurrentSlice?.Id != sliceId && Slices.FirstOrDefault(s => s.Id == sliceId) is { } slice)
        {
            await SelectSliceAsync(slice).ConfigureAwait(true);
        }

        if (position.FilePath is { } path && (SelectedFile?.Path != path || IsSourceView)
            && ((Scope is null ? Files : ScopeFiles).FirstOrDefault(f => f.Path == path) ?? Files.FirstOrDefault(f => f.Path == path)) is { } file)
        {
            await SelectFileAsync(file).ConfigureAwait(true);
        }

        if (position.Place is { } place && place.Path == ShownPath)
        {
            PlaceRestoreRequested?.Invoke(this, place);
        }
    }

    /// <summary>The window chooses where the pull request opens, once, when its details first arrive.</summary>
    private void ApplyInitialMode()
    {
        if (!ChooseModeOnOpen || _initialModeApplied || Details is not { } details || IsLocal)
        {
            return;
        }

        _initialModeApplied = true;
        string viewer = ViewerLogin.Length > 0 ? ViewerLogin : details.ViewerLogin;
        TimelineItem? mine = ViewerReviews().LastOrDefault();
        OpenContext context = new OpenContext(
            IsLocal,
            ViewerIsAuthor,
            details.Reviewers.Any(r => FeedbackRules.SameLogin(r.Login, viewer) && r.IsRequested),
            mine is null ? null : mine.CommitSha.Length > 0 ? mine.CommitSha : details.LastReviewedIsOpen ? null : details.LastReviewedSha,
            details.HeadSha.Length > 0 ? details.HeadSha : _headSha,
            OtherPeopleReviewed(),
            RememberedMode);
        (ReviewMode mode, bool sinceMine) = FeedbackRules.InitialMode(context);
        if (mode == ReviewMode.Feedback)
        {
            OpenFeedback(null, chosen: false);
            if (sinceMine)
            {
                ShowSinceReview(viewer);
            }
        }
    }

    // Pages, grouping, filter -------------------------------------------------------------------------------------

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFeedbackComments), nameof(IsFeedbackSince), nameof(IsFeedbackConversation), nameof(IsFeedbackChecks))]
    public partial FeedbackPage FeedbackPage { get; set; }

    public bool IsFeedbackComments => FeedbackPage == FeedbackPage.Comments;

    public bool IsFeedbackSince => FeedbackPage == FeedbackPage.SinceReview;

    public bool IsFeedbackConversation => FeedbackPage == FeedbackPage.Conversation;

    public bool IsFeedbackChecks => FeedbackPage == FeedbackPage.Checks;

    [RelayCommand]
    public void ShowFeedbackPage(FeedbackPage page) => FeedbackPage = page;

    partial void OnFeedbackPageChanged(FeedbackPage value)
    {
        if (value == FeedbackPage.SinceReview)
        {
            _ = LoadSinceAsync();
        }
    }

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

    // The list ----------------------------------------------------------------------------------------------------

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
    public bool FeedbackCountNeedsYou => ViewerIsAuthor && FeedbackCount > 0;

    public string FeedbackSwitchTip => ViewerIsAuthor
        ? string.Create(CultureInfo.InvariantCulture, $"Review comments: {FeedbackCount} need you (Shift+F)")
        : string.Create(CultureInfo.InvariantCulture, $"Review comments: {FeedbackCount} waiting on {Author} (Shift+F)");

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
                FeedbackState.WaitingOnAuthor => ViewerIsAuthor ? "needing you" : $"waiting on {Author}",
                FeedbackState.WaitingOnReviewer => "waiting on reviewers",
                _ => "resolved",
            };
            return string.Create(CultureInfo.InvariantCulture, $"{index} of {peers.Count} {what}");
        }
    }

    public bool HasFeedback => _feedbackItems.Count > 0;

    public string FeedbackEmptyText => !HasFeedback
        ? Timeline.Any(t => t.IsReview) ? "Reviews, but no line comments. The Conversation has what they said." : "No reviews yet."
        : "Nothing matches the filter.";

    public bool ShowFeedbackEmpty => FeedbackGroups.All(g => g.IsEmpty);

    /// <summary>Rebuilds the queue, its groups, counts and the readiness bar. Cheap; called whenever an input moves.</summary>
    private void RefreshFeedback()
    {
        if (_refreshingFeedback || IsLocal)
        {
            return;
        }

        _refreshingFeedback = true;
        try
        {
            string author = Author;
            string viewer = ViewerLogin;
            DateTimeOffset now = Now;
            _feedbackItems = [.. Threads.Where(t => !FeedbackRules.IsDraftOnly(t.Model)).Select(t => ItemFor(t, author, viewer, now))];
            foreach (ThreadViewModel thread in Threads)
            {
                FeedbackItemViewModel? item = _feedbackItems.FirstOrDefault(i => i.Id == thread.Id);
                thread.FeedbackStateText = item is null || item.IsResolved ? "" : item.State switch
                {
                    FeedbackState.WaitingOnAuthor => ViewerIsAuthor ? "Needs you" : "Waiting on the author",
                    _ => item.IsReplyQueued ? "Reply queued" : "Waiting on reviewer",
                };
                thread.FeedbackHint = item is { LooksAddressed: true } ? "looks addressed" : "";
                thread.FeedbackNeedsYou = item is { State: FeedbackState.WaitingOnAuthor } && ViewerIsAuthor;
            }

            _reviewerModels = Details is { } details ? [.. details.Reviewers] : _reviewerModels;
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
        bool queued = ViewerIsAuthor && !thread.IsResolved
                     && (FeedbackRules.HasQueuedReply(thread.Model, author) || PendingComments.Any(c => c.Model.IsReply && c.Model.ThreadId == thread.Id));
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
            group.PropertyChanged += OnGroupChanged;
        }

        FeedbackGroups.ReplaceWith(groups);
        FeedbackItemViewModel? keep = SelectedFeedback is { } selected ? shown.FirstOrDefault(i => i.Id == selected.Id) : null;
        SelectFeedback(keep is not null && VisibleFeedback().Contains(keep) ? keep
            : VisibleFeedback().FirstOrDefault(i => i.State == FeedbackState.WaitingOnAuthor) ?? VisibleFeedback().FirstOrDefault());
    }

    private void OnGroupChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (sender is FeedbackGroupViewModel group && e.PropertyName == nameof(FeedbackGroupViewModel.IsCollapsed))
        {
            _groupCollapsed[group.Key] = group.IsCollapsed;
        }
    }

    private List<FeedbackGroupViewModel> StateGroups(List<FeedbackItemViewModel> shown)
    {
        IEnumerable<FeedbackItemViewModel> In(FeedbackState state) => shown.Where(i => i.State == state).OrderBy(LabelOrder).ThenBy(WrittenAt);
        FeedbackGroupViewModel waiting = new FeedbackGroupViewModel("state:author", ViewerIsAuthor ? "Needs you" : "Waiting on the author", [.. In(FeedbackState.WaitingOnAuthor)],
            Collapsed("state:author", false))
        { Hint = ViewerIsAuthor ? "J / K to move" : "a reviewer has the last word" };
        FeedbackGroupViewModel reviewer = new FeedbackGroupViewModel("state:reviewer", "Waiting on reviewer", [.. In(FeedbackState.WaitingOnReviewer)], Collapsed("state:reviewer", false))
        { Hint = ViewerIsAuthor ? "you replied last" : "the author replied last" };
        FeedbackGroupViewModel resolved = new FeedbackGroupViewModel("state:resolved", "Resolved", [.. In(FeedbackState.Resolved)], Collapsed("state:resolved", true));
        return [waiting, reviewer, resolved];
    }

    private List<FeedbackGroupViewModel> ReviewerGroups(List<FeedbackItemViewModel> shown)
    {
        List<TimelineItem> reviews = Timeline.Select(t => t.Model).Where(t => t.Kind == TimelineItemKind.Review && !FeedbackRules.SameLogin(t.Author, Author)).ToList();
        List<string> logins = reviews.Select(r => r.Author).Concat(shown.Select(i => i.Reviewer)).Where(l => l.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<FeedbackGroupViewModel> groups = new List<FeedbackGroupViewModel>();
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

        List<string> parts = new List<string> { InboxItemViewModel.Age(review.CreatedAt?.ToDateTimeOffset() ?? Now, Now) };
        if (allSettledBot)
        {
            parts.Add(string.Create(CultureInfo.InvariantCulture, $"{comments} {(comments == 1 ? "comment" : "comments")}, all settled"));
            return string.Join(" · ", parts);
        }

        if (review.CommitSha.Length > 0)
        {
            int? behind = CommitsAfter(review.CommitSha);
            parts.Add($"reviewed {FeedbackRules.ShortSha(review.CommitSha)}");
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
        int index = Commits.ToList().FindIndex(c => c.Model.Sha == sha || (sha.Length >= 7 && c.Model.Sha.StartsWith(sha, StringComparison.Ordinal)));
        return index < 0 ? null : Commits.Count - index - 1;
    }

    private List<FeedbackGroupViewModel> FileGroups(List<FeedbackItemViewModel> shown)
    {
        Dictionary<string, int> order = Files.Select((f, i) => (f.Path, i)).ToDictionary(x => x.Path, x => x.i, StringComparer.Ordinal);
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
        List<FeedbackReviewerViewModel> people = new List<FeedbackReviewerViewModel>();
        IEnumerable<string> logins = _reviewerModels.Select(r => r.Login)
            .Concat(Timeline.Where(t => t.IsReview).Select(t => t.Author))
            .Concat(_feedbackItems.Select(i => i.Reviewer))
            .Where(l => l.Length > 0 && !FeedbackRules.SameLogin(l, Author))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (string login in logins.Where(l => !FeedbackRules.IsBot(l)))
        {
            Reviewer? model = _reviewerModels.FirstOrDefault(r => FeedbackRules.SameLogin(r.Login, login));
            TimelineItem? reviewed = Timeline.LastOrDefault(t => t.IsReview && FeedbackRules.SameLogin(t.Author, login))?.Model;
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
        ReadinessReviewers.ReplaceWith(people.Where(p => p.VerdictText.Length > 0 && !FeedbackRules.SameLogin(p.Login, ViewerLogin))
            .Concat(botReviews.Select(b => new FeedbackReviewerViewModel(b.Login, b.HasVerdict ? b.Verdict : null, b.IsRequested, 0, isBot: true))));
    }

    // Selection and keys -------------------------------------------------------------------------------------------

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
        await GoToThreadAsync(item.Thread).ConfigureAwait(true);
    }

    // Replying -----------------------------------------------------------------------------------------------------

    /// <summary>The selected thread's reply, shared with its card in the diff.</summary>
    public string FeedbackPrimaryLabel => ViewerIsAuthor ? "Queue reply and resolve" : "Reply";

    public bool CanResolveSelected => SelectedFeedback is { CanResolve: true } && !ViewerIsAuthor;

    /// <summary>"Only you can see them until you post them from Since review" and the like, under the reply box.</summary>
    public string FeedbackReplyNote => ViewerIsAuthor
        ? QueuedReplyCount switch
        {
            0 => "Replies wait in your pending review until you post them, together, from Since review or the Replies tab.",
            1 => "1 reply queued. Only you can see it until you post it from Since review.",
            var n => string.Create(CultureInfo.InvariantCulture, $"{n} replies queued. Only you can see them until you post them from Since review."),
        }
        : HasPendingReview
            ? "You have a review in progress, so a reply goes into it and posts when you submit."
            : "Replies post straight away: you have no review to batch them into.";

    /// <summary>Ctrl+Enter in the reply box: the author queues and resolves, anyone else replies.</summary>
    public Task SendFeedbackReplyAsync() => ViewerIsAuthor ? QueueFeedbackReplyAsync(resolve: true) : ReplyToFeedbackAsync();

    [RelayCommand]
    public Task QueueReplyAndResolveAsync() => QueueFeedbackReplyAsync(resolve: true);

    [RelayCommand]
    public Task QueueReplyAsync() => QueueFeedbackReplyAsync(resolve: false);

    /// <summary>
    /// The author's reply goes into their pending review (as GitHub requires for batching), to post with the others.
    /// "And resolve" is remembered here and sent with the submit, so the thread resolves after the reply posts.
    /// </summary>
    public async Task QueueFeedbackReplyAsync(bool resolve)
    {
        if (SelectedFeedback is not { } item || item.Thread.IsBusy || string.IsNullOrWhiteSpace(item.Thread.ReplyDraft))
        {
            return;
        }

        ThreadViewModel thread = item.Thread;
        thread.IsBusy = true;
        thread.Error = null;
        try
        {
            PendingReview pending = await _source.AddPendingCommentAsync(
                new AddPendingCommentRequest
                {
                    PullRequest = Ref,
                    Path = thread.Path,
                    Side = thread.Model.Side,
                    Line = thread.Model.Line > 0 ? thread.Model.Line : thread.Model.OriginalLine,
                    Body = thread.ReplyDraft.Trim(),
                    ReplyToThreadId = thread.Id,
                },
                _lifetime.Token).ConfigureAwait(true);
            if (resolve)
            {
                _resolveIntents.Add(thread.Id);
            }
            else
            {
                _resolveIntents.Remove(thread.Id);
            }

            thread.ReplyDraft = "";
            ApplyPendingReview(pending);
            Toast = resolve ? "Reply queued; the thread resolves when you post your replies" : "Reply queued in your pending review";
        }
        catch (RpcException ex)
        {
            thread.Error = ex.Status.Detail;
        }
        finally
        {
            thread.IsBusy = false;
        }
    }

    /// <summary>Not the author: a reply posts at once, unless the viewer has a review in progress, which it joins.</summary>
    [RelayCommand]
    public async Task ReplyToFeedbackAsync()
    {
        if (SelectedFeedback is not { } item || item.Thread.IsBusy || string.IsNullOrWhiteSpace(item.Thread.ReplyDraft))
        {
            return;
        }

        if (!HasPendingReview)
        {
            await ReplyAsync(item.Thread).ConfigureAwait(true);
            RefreshFeedback();
            return;
        }

        ThreadViewModel thread = item.Thread;
        thread.IsBusy = true;
        thread.Error = null;
        try
        {
            ApplyPendingReview(await _source.AddPendingCommentAsync(
                new AddPendingCommentRequest
                {
                    PullRequest = Ref,
                    Path = thread.Path,
                    Side = thread.Model.Side,
                    Line = thread.Model.Line > 0 ? thread.Model.Line : thread.Model.OriginalLine,
                    Body = thread.ReplyDraft.Trim(),
                    ReplyToThreadId = thread.Id,
                },
                _lifetime.Token).ConfigureAwait(true));
            thread.ReplyDraft = "";
            Toast = "Reply added to your pending review";
        }
        catch (RpcException ex)
        {
            thread.Error = ex.Status.Detail;
        }
        finally
        {
            thread.IsBusy = false;
        }
    }

    /// <summary>
    /// E. For anyone who may: resolve now. For the author with a reply queued: resolve after it posts (again to
    /// cancel); without one, resolve now.
    /// </summary>
    [RelayCommand]
    public async Task ResolveFeedbackAsync()
    {
        if (SelectedFeedback is not { } item || item.IsResolved)
        {
            return;
        }

        if (ViewerIsAuthor && item.IsReplyQueued)
        {
            if (!_resolveIntents.Remove(item.Id))
            {
                _resolveIntents.Add(item.Id);
            }

            Toast = _resolveIntents.Contains(item.Id) ? "Resolves when your replies post" : "Won't resolve when your replies post";
            RefreshFeedback();
            return;
        }

        if (!item.CanResolve)
        {
            Toast = "You can't resolve this thread on GitHub.";
            return;
        }

        await ResolveAsync(item.Thread).ConfigureAwait(true);
        RefreshFeedback();
    }

    /// <summary>Threads to resolve after the review posts: the "and resolve" replies still queued.</summary>
    private List<string> QueuedResolves() =>
        [.. _resolveIntents.Where(id => PendingComments.Any(c => c.Model.IsReply && c.Model.ThreadId == id))];

    // Re-requesting ------------------------------------------------------------------------------------------------

    /// <summary>People who already reviewed (bots can't be asked).</summary>
    public IReadOnlyList<string> RerequestCandidates => [.. FeedbackRules.PeopleReviews(Timeline.Select(t => t.Model), Author)
        .Select(r => r.Author).Distinct(StringComparer.OrdinalIgnoreCase)];

    public bool CanRerequest => ViewerIsAuthor && RerequestCandidates.Count > 0;

    [RelayCommand]
    public async Task RerequestAsync(string? login)
    {
        List<string> logins = login is { Length: > 0 } one ? [one] : RerequestCandidates.ToList();
        if (logins.Count == 0)
        {
            return;
        }

        try
        {
            RequestReviewersReply reply = await _source.RequestReviewersAsync(Ref, logins, _lifetime.Token).ConfigureAwait(true);
            ApplyReviewers(reply.Reviewers);
            Toast = $"Asked {Names(logins)} to review again";
        }
        catch (RpcException ex)
        {
            Toast = ex.StatusCode == StatusCode.PermissionDenied ? $"Couldn't re-request review: {ex.Status.Detail}" : $"Couldn't re-request review: {ex.Status.Detail}";
        }
    }

    private void ApplyReviewers(IEnumerable<Reviewer> reviewers)
    {
        List<Reviewer> list = reviewers.ToList();
        if (Details is { } details)
        {
            details.Reviewers.Clear();
            details.Reviewers.AddRange(list);
        }

        _reviewerModels = list;
        Reviewers.ReplaceWith(list.Select(r => new ReviewerViewModel(r)));
        RefreshFeedback();
    }

    private static string Names(List<string> logins) => logins.Count switch
    {
        0 => "",
        1 => logins[0],
        2 => $"{logins[0]} and {logins[1]}",
        _ => string.Join(", ", logins.Take(logins.Count - 1)) + " and " + logins[^1],
    };

    // The readiness bar -----------------------------------------------------------------------------------------------

    public ObservableCollection<FeedbackReviewerViewModel> ReadinessReviewers { get; } = [];

    // People decide the verdict; a bot's only counts while no person has reviewed (else "No reviews yet" would sit next
    // to the bot's "Changes requested").
    private List<FeedbackReviewerViewModel> PeopleWithVerdict(ReviewVerdict verdict)
    {
        bool anyPerson = ReadinessReviewers.Any(r => !r.IsBot);
        return [.. ReadinessReviewers.Where(r => (!anyPerson || !r.IsBot) && (verdict == ReviewVerdict.ChangesRequested ? r.IsChangesRequested : r.IsApproved))];
    }

    /// <summary>The plain verdict, first: "Blocked:", "Approved", "Waiting for review", "No reviews yet".</summary>
    public string ReadinessVerdict => PeopleWithVerdict(ReviewVerdict.ChangesRequested).Count > 0 ? "Blocked:"
        : PeopleWithVerdict(ReviewVerdict.Approved).Count > 0 ? "Approved"
        : _reviewerModels.Any(r => r.IsRequested) ? "Waiting for review"
        : ReadinessReviewers.Count > 0 ? "Reviewed"
        : "No reviews yet";

    public string ReadinessDetail
    {
        get
        {
            List<FeedbackReviewerViewModel> blocking = PeopleWithVerdict(ReviewVerdict.ChangesRequested);
            if (blocking.Count > 0)
            {
                return $"{Names([.. blocking.Select(b => b.Login)])} requested changes";
            }

            List<FeedbackReviewerViewModel> approved = PeopleWithVerdict(ReviewVerdict.Approved);
            if (approved.Count > 0)
            {
                return $"by {Names([.. approved.Select(a => a.Login)])}";
            }

            List<string> requested = _reviewerModels.Where(r => r.IsRequested).Select(r => r.Login).ToList();
            return requested.Count > 0 ? $"from {Names(requested)}" : ReadinessReviewers.Count > 0 ? "comments, no verdict yet" : "";
        }
    }

    public bool ReadinessIsBlocked => ReadinessVerdict == "Blocked:";

    public bool ReadinessIsApproved => ReadinessVerdict == "Approved";

    public bool ReadinessIsNeutral => !ReadinessIsBlocked && !ReadinessIsApproved;

    /// <summary>"You haven't reviewed" on someone else's pull request.</summary>
    public string ViewerReviewNote => ViewerIsAuthor || ViewerReviews().Any() ? "" : "You haven't reviewed";

    public bool HasViewerReviewNote => ViewerReviewNote.Length > 0;

    /// <summary>"✓ 9 passed", "2 failing", "3 running".</summary>
    public string ChecksSummaryLabel => Checks.Count == 0 ? "No checks"
        : ChecksFailing ? string.Create(CultureInfo.InvariantCulture, $"{Checks.Count(c => c.Model.State == CheckState.Failure)} failing")
        : Checks.Any(c => c.Model.State == CheckState.Pending) ? string.Create(CultureInfo.InvariantCulture, $"{Checks.Count(c => c.Model.State == CheckState.Pending)} running")
        : string.Create(CultureInfo.InvariantCulture, $"✓ {Checks.Count} passed");

    private IEnumerable<TimelineItem> ViewerReviews() =>
        Timeline.Select(t => t.Model).Where(t => t.Kind == TimelineItemKind.Review && ViewerLogin.Length > 0 && FeedbackRules.SameLogin(t.Author, ViewerLogin))
            .OrderBy(t => t.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue);

    /// <summary>Someone other than the viewer and the author (and not a bot) submitted a review.</summary>
    private bool OtherPeopleReviewed() =>
        FeedbackRules.PeopleReviews(Timeline.Select(t => t.Model), Author).Any(r => !FeedbackRules.SameLogin(r.Author, ViewerLogin));

    // Review mode's entry points ---------------------------------------------------------------------------------------

    /// <summary>On the author's own pull request the Review tab is about replies.</summary>
    public string ReviewTabTitle => ViewerIsAuthor ? "Replies" : "Review";

    public bool IsRepliesTab => ViewerIsAuthor;

    public bool IsVerdictReviewTab => !ViewerIsAuthor;

    /// <summary>The Review tab's comment list; on the author's own pull request only when there are comments besides replies.</summary>
    public bool ShowsCommentsSection => !ViewerIsAuthor || ReviewGroups.Count > 0;

    /// <summary>"Already reviewed by 2 people": others reviewed before the viewer, who hasn't opened Feedback here yet.</summary>
    public bool ShowAlreadyReviewed => CanPost && !ViewerIsAuthor && !FeedbackSeen && AlreadyReviewers.Count > 0;

    public ObservableCollection<FeedbackReviewerViewModel> AlreadyReviewers { get; } = [];

    public string AlreadyReviewedTitle => AlreadyReviewers.Count == 1 ? "Already reviewed by 1 person"
        : string.Create(CultureInfo.InvariantCulture, $"Already reviewed by {AlreadyReviewers.Count} people");

    public string AlreadyReviewedText
    {
        get
        {
            int waiting = FeedbackCount;
            int addressed = _feedbackItems.Count(i => i.State == FeedbackState.WaitingOnAuthor && i.LooksAddressed);
            string count = waiting == 1 ? "1 comment" : string.Create(CultureInfo.InvariantCulture, $"{waiting} comments");
            string looks = addressed switch
            {
                0 => "",
                1 when waiting == 1 => ", and it looks addressed",
                _ => string.Create(CultureInfo.InvariantCulture, $", {addressed} of them {(addressed == 1 ? "looks" : "look")} addressed"),
            };
            return waiting == 0
                ? "Nothing of theirs is waiting on the author. Reading what they said first avoids saying it twice."
                : $"{count} waiting on {Author}{looks}. Reading them first avoids saying the same thing twice.";
        }
    }

    // Since review ------------------------------------------------------------------------------------------------------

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
        FeedbackRules.PeopleReviews(Timeline.Select(t => t.Model), Author).LastOrDefault(r => r.CommitSha.Length > 0) is { } newest ? CommitsAfter(newest.CommitSha) : null;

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
        bool mine = FeedbackRules.SameLogin(login, ViewerLogin);
        SinceChipViewModel? chip = SinceChips.FirstOrDefault(c => mine ? c.Login == "" : FeedbackRules.SameLogin(c.Login, login)) ?? SinceChips.FirstOrDefault();
        FeedbackPage = FeedbackPage.SinceReview;
        SelectSinceChip(chip);
    }

    /// <summary>Who the since page can compare from: each reviewer's latest review, the viewer's own first.</summary>
    public IReadOnlyList<(string Login, string Sha)> SinceBases()
    {
        List<(string, string)> bases = new List<(string, string)>();
        List<TimelineItem> reviews = Timeline.Select(t => t.Model).Where(t => t.Kind == TimelineItemKind.Review && !FeedbackRules.SameLogin(t.Author, Author))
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
        int mine = bases.FindIndex(b => FeedbackRules.SameLogin(b.Item1, ViewerLogin));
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
        List<SinceChipViewModel> chips = bases.Select(b => FeedbackRules.SameLogin(b.Login, ViewerLogin)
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
        List<(DateTimeOffset At, TimelineStopViewModel Stop)> stops = new List<(DateTimeOffset At, TimelineStopViewModel Stop)>();
        List<CommitViewModel> commits = Commits.ToList();
        List<TimelineItem> reviews = Timeline.Where(t => t.IsReview && !FeedbackRules.SameLogin(t.Author, Author)).Select(t => t.Model)
            .OrderBy(t => t.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue).ToList();
        List<CommitViewModel> run = new List<CommitViewModel>();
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
            return (at, new TimelineStopViewModel(who + what, InboxItemViewModel.Age(at, Now).Replace(" ago", "", StringComparison.Ordinal), kind));
        }
    }

    /// <summary>The reviewer's open threads: which are ready to go back to them, and which aren't.</summary>
    private void BuildSinceChecklist()
    {
        string? login = SinceBase is { Login: "" } ? ViewerLogin : SinceBase?.Login;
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

    private static string RepliedLabel(FeedbackItemViewModel item) =>
        item.Model.Comments.LastOrDefault(c => !c.IsPending)?.CreatedAt is { } at ? "replied " + InboxItemViewModel.Age(at.ToDateTimeOffset(), Now) : "replied";

    public string ChecklistTitle => SinceBase is null ? ""
        : SinceBase.Login == "" ? "Your comments"
        : ViewerIsAuthor ? $"Before you re-request {SinceBase.Login}"
        : $"Where {SinceBase.Login}'s comments stand";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSinceMustFixWarning))]
    public partial string? SinceMustFixWarning { get; private set; }

    public bool HasSinceMustFixWarning => SinceMustFixWarning is not null;

    /// <summary>"Post 2 replies and re-request priya-n".</summary>
    public string SinceRerequestLabel => SinceBase is { Login.Length: > 0 } chip
        ? $"Post {RepliesWord(QueuedReplyCount)} and re-request {chip.Login}"
        : $"Post {RepliesWord(QueuedReplyCount)}";

    private static string RepliesWord(int n) => n == 1 ? "1 reply" : string.Create(CultureInfo.InvariantCulture, $"{n} replies");

    /// <summary>Loads the files changed from the chosen base to the head, with the reviewer's threads pinned in them.</summary>
    public async Task LoadSinceAsync()
    {
        if (SinceBase is not { } chip || IsLocal)
        {
            SinceFiles.Clear();
            SinceUntouched.Clear();
            OnPropertyChanged(nameof(HasSinceFiles));
            OnPropertyChanged(nameof(HasSinceUntouched));
            return;
        }

        int version = ++_sinceVersion;
        string login = chip.Login == "" ? ViewerLogin : chip.Login;
        string head = _headSha.Length > 0 ? _headSha : Details?.HeadSha ?? "";
        IsSinceLoading = true;
        try
        {
            CommitRange range = new CommitRange { FromSha = chip.BaseSha, ToSha = head };
            DiffRange diffRange = await _source.GetDiffRangeAsync(new GetDiffRangeRequest { PullRequest = Ref, Range = range }, _lifetime.Token).ConfigureAwait(true);
            List<SinceFileViewModel> files = new List<SinceFileViewModel>();
            List<FeedbackItemViewModel> theirs = _feedbackItems.Where(i => !i.IsResolved && FeedbackRules.SameLogin(i.Reviewer, login)).ToList();
            HashSet<string> placed = new HashSet<string>(StringComparer.Ordinal);
            int added = 0, removed = 0;
            foreach (ChangedFileSummary summary in diffRange.Files.Where(f => !f.IsMechanical))
            {
                FileDiff diff = await _source.GetFileDiffAsync(new GetFileDiffRequest { PullRequest = Ref, Path = summary.Path, Range = range }, _lifetime.Token).ConfigureAwait(true);
                if (version != _sinceVersion)
                {
                    return;
                }

                List<SinceRowViewModel> rows = new List<SinceRowViewModel>();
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
                $"{FeedbackRules.ShortSha(chip.BaseSha)} → {FeedbackRules.ShortSha(head)} · {files.Count} {(files.Count == 1 ? "file" : "files")} · +{added} −{removed}");
            SinceNote = diffRange.Note.Length > 0 ? diffRange.Note : null;
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Cancelled)
        {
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

    /// <summary>A since-page card's "Write a reply" / "Edit queued reply" / "Open in Comments": that thread on the Comments page.</summary>
    [RelayCommand]
    public void OpenInComments(FeedbackItemViewModel? item)
    {
        if (item is null)
        {
            return;
        }

        FeedbackPage = FeedbackPage.Comments;
        RevealFeedback(item.Id);
        if (SelectedQueuedReply is { } queued)
        {
            EditPending(queued);
        }
    }

    /// <summary>The author's queued reply on the selected thread, shown (and editable) in the inspector.</summary>
    public PendingCommentViewModel? SelectedQueuedReply => SelectedFeedback is { } item
        ? PendingComments.FirstOrDefault(c => c.Model.IsReply && c.Model.ThreadId == item.Id)
        : null;

    public bool HasSelectedQueuedReply => SelectedQueuedReply is not null;

    /// <summary>The reply box shows unless the author already queued one (they edit that instead).</summary>
    public bool ShowsFeedbackReplyBox => SelectedFeedback is { Thread.CanReply: true } && !HasSelectedQueuedReply;

    /// <summary>"Queue reply" (without resolving) is the author's second button.</summary>
    public bool ShowsQueueReply => ViewerIsAuthor && ShowsFeedbackReplyBox;

    // Posting replies --------------------------------------------------------------------------------------------------

    public int QueuedReplyCount => PendingComments.Count(c => c.Model.IsReply);

    public bool HasQueuedReplies => QueuedReplyCount > 0;

    /// <summary>The Replies tab's re-request choices: people who already reviewed.</summary>
    public ObservableCollection<RerequestChoiceViewModel> RerequestChoices { get; } = [];

    /// <summary>"Post 2 replies" or "Post 2 replies and re-request priya-n", from the Replies tab's choices.</summary>
    public string PostRepliesLabel
    {
        get
        {
            List<string> chosen = RerequestChoices.Where(c => c.IsChecked).Select(c => c.Login).ToList();
            string what = PendingComments.Count == QueuedReplyCount ? RepliesWord(QueuedReplyCount)
                : PendingComments.Count == 1 ? "1 comment" : string.Create(CultureInfo.InvariantCulture, $"{PendingComments.Count} comments");
            return chosen.Count == 0 ? $"Post {what}" : $"Post {what} and re-request {Names(chosen)}";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFollowUpError))]
    public partial string? FollowUpError { get; private set; }

    public bool HasFollowUpError => FollowUpError is not null;

    private void BuildReplies()
    {
        QueuedReplies.ReplaceWith(PendingComments.Where(c => c.Model.IsReply).Select(c => new QueuedReplyViewModel(c, _resolveIntents.Contains(c.Model.ThreadId))));
        IReadOnlyList<string> candidates = RerequestCandidates;
        if (!candidates.SequenceEqual(RerequestChoices.Select(c => c.Login), StringComparer.OrdinalIgnoreCase))
        {
            foreach (RerequestChoiceViewModel old in RerequestChoices)
            {
                old.PropertyChanged -= OnRerequestChoiceChanged;
            }

            List<RerequestChoiceViewModel> choices = candidates.Select(l => new RerequestChoiceViewModel(l) { IsChecked = VerdictOf(l) == ReviewVerdict.ChangesRequested }).ToList();
            foreach (RerequestChoiceViewModel choice in choices)
            {
                choice.PropertyChanged += OnRerequestChoiceChanged;
            }

            RerequestChoices.ReplaceWith(choices);
        }

        AlreadyReviewers.ReplaceWith(ReadinessReviewers.Where(r => !r.IsBot && (r.IsApproved || r.IsChangesRequested || r.VerdictText == "Commented")
            && !FeedbackRules.SameLogin(r.Login, ViewerLogin)));
        OnPropertyChanged(nameof(QueuedReplyCount));
        OnPropertyChanged(nameof(HasQueuedReplies));
        OnPropertyChanged(nameof(PostRepliesLabel));
        OnPropertyChanged(nameof(SinceRerequestLabel));
        OnPropertyChanged(nameof(FeedbackReplyNote));
        OnPropertyChanged(nameof(SelectedQueuedReply));
        OnPropertyChanged(nameof(HasSelectedQueuedReply));
        OnPropertyChanged(nameof(ShowsFeedbackReplyBox));
        OnPropertyChanged(nameof(ShowsQueueReply));
        OnPropertyChanged(nameof(FeedbackPositionLabel));
    }

    private void OnRerequestChoiceChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e) => OnPropertyChanged(nameof(PostRepliesLabel));

    /// <summary>"Post N replies and re-request X" on Since review.</summary>
    [RelayCommand]
    public Task PostRepliesAndRerequestAsync() =>
        PostRepliesAsync(SinceBase is { Login.Length: > 0 } chip ? [chip.Login] : []);

    [RelayCommand]
    public Task PostRepliesOnlyAsync() => PostRepliesAsync([]);

    /// <summary>The Replies tab's Post: with whoever is ticked to re-request.</summary>
    [RelayCommand]
    public Task PostRepliesFromTabAsync() => PostRepliesAsync([.. RerequestChoices.Where(c => c.IsChecked).Select(c => c.Login)]);

    /// <summary>
    /// Submits the pending review as a comment: the queued replies post, the "and resolve" threads resolve, and the
    /// named reviewers are asked again. A failure after the review posted (resolving, re-requesting) is shown, not hidden.
    /// </summary>
    public async Task<bool> PostRepliesAsync(IReadOnlyList<string> reviewers)
    {
        if (PendingComments.Count == 0)
        {
            if (reviewers.Count > 0)
            {
                await RerequestAsync(reviewers.Count == 1 ? reviewers[0] : null).ConfigureAwait(true);
                return true;
            }

            Toast = "No replies queued yet.";
            return false;
        }

        return await SubmitAsync(ReviewEvent.Comment, reviewers).ConfigureAwait(true);
    }

    // Thread changes ----------------------------------------------------------------------------------------------------

    /// <summary>Asks the engine which threads later commits changed, when the threads or the head moved since the last ask.</summary>
    private void RequestThreadChanges()
    {
        if (IsLocal || Threads.Count == 0)
        {
            return;
        }

        string signature = _headSha + "|" + string.Join(",", Threads.Select(t => t.Id + ":" + t.Model.OriginalCommitSha));
        if (signature == _changesSignature)
        {
            return;
        }

        _changesSignature = signature;
        _ = LoadThreadChangesAsync(++_changesVersion);
    }

    private async Task LoadThreadChangesAsync(int version)
    {
        try
        {
            ThreadChanges changes = await _source.GetThreadChangesAsync(Ref, _lifetime.Token).ConfigureAwait(true);
            if (version != _changesVersion)
            {
                return;
            }

            _threadChanges.Clear();
            foreach (ThreadChange change in changes.Changes)
            {
                _threadChanges[change.ThreadId] = change;
            }

            RefreshFeedback();
        }
        catch (RpcException ex) when (ex.StatusCode != StatusCode.Cancelled)
        {
            // An engine without thread changes: the queue still works, just without "looks addressed".
            _changesSignature = "";
        }
        catch (Services.EngineUnavailableException)
        {
            _changesSignature = "";
        }
        catch (OperationCanceledException)
        {
        }
        catch (NotSupportedException)
        {
        }
    }

    private void ResetFeedback()
    {
        _threadChanges.Clear();
        _changesSignature = "";
        _feedbackItems = [];
        FeedbackGroups.Clear();
        SinceFiles.Clear();
        SinceUntouched.Clear();
        SelectedFeedback = null;
        FollowUpError = null;
    }
}
