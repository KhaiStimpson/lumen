using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// Feedback: the pull request's second mode. Review comments collected into a queue, grouped by state, reviewer or
/// file, with what changed since each comment and a reply box. On the author's own pull request replies are queued in
/// their pending review and post together (with resolves and a re-request); for anyone else a reply posts at once,
/// unless they have a review in progress. Shift+F switches, and coming back to Review lands where the reader left.
/// The threads, the timeline, the pending review and where the reader is in Review belong to the review; this reads
/// them and asks it to reply, resolve, submit or go back to a place.
/// </summary>
public sealed partial class FeedbackViewModel : ObservableObject
{
    private readonly PullRequestViewModel _review;
    private readonly IReviewSource _source;
    private readonly CancellationToken _lifetime;
    private readonly HashSet<string> _resolveIntents = new(StringComparer.Ordinal);
    private readonly HashSet<string> _prefilled = new(StringComparer.Ordinal);
    private readonly Dictionary<string, bool> _groupCollapsed = new(StringComparer.Ordinal);
    private readonly HashSet<string> _resolvedShown = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ThreadChange> _threadChanges = new(StringComparer.Ordinal);
    private List<FeedbackItemViewModel> _feedbackItems = [];
    private List<Reviewer> _reviewerModels = [];
    private ReviewPosition? _reviewPosition;
    private bool _refreshingFeedback;
    private bool _initialModeApplied;
    private string _changesSignature = "";
    private int _changesVersion;
    private int _sinceVersion;

    internal FeedbackViewModel(PullRequestViewModel review, IReviewSource source, CancellationToken lifetime)
    {
        _review = review;
        _source = source;
        _lifetime = lifetime;
    }

    /// <summary>Where the reader was in Review when they went to Feedback, so Shift+F brings them back there.</summary>
    private sealed record ReviewPosition(PullRequestTab Tab, bool FileList, string? SliceId, string? FilePath, NavigationPlace? Place);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFeedbackMode), nameof(IsReviewMode))]
    public partial ReviewMode Mode { get; private set; }

    public bool IsFeedbackMode => Mode == ReviewMode.Feedback;

    public bool IsReviewMode => Mode == ReviewMode.Review;

    /// <summary>Feedback exists for pull requests; a local branch has nobody's comments.</summary>
    public bool HasFeedbackMode => _review.CanPost;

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
        NavigationPlace? place = _review.CurrentPlaceProvider?.Invoke();
        if (place is { IsSource: false, Line: > 0 } && _review.Threads.FirstOrDefault(t => t.Path == place.Path && !t.IsPendingOnly && !t.IsOutdated
                && t.Side == place.Side && place.Line >= (t.Model.StartLine > 0 ? t.Model.StartLine : t.Model.Line) && place.Line <= t.Model.Line) is { } atCaret)
        {
            return atCaret;
        }

        return _review.CurrentThread is { IsPendingOnly: false } current && current.Path == _review.ShownPath ? current : null;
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
            _reviewPosition = new ReviewPosition(_review.Tab, _review.ShowFileList, _review.Slices.CurrentSlice?.Id, _review.SelectedFile?.Path, _review.CurrentPlace());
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
        _review.ShowFileList = position.FileList;
        _review.Tab = position.Tab;
        if (position.SliceId is { } sliceId && _review.Slices.CurrentSlice?.Id != sliceId && _review.Slices.All.FirstOrDefault(s => s.Id == sliceId) is { } slice)
        {
            await _review.Slices.SelectSliceAsync(slice).ConfigureAwait(true);
        }

        if (position.FilePath is { } path && (_review.SelectedFile?.Path != path || _review.IsSourceView)
            && ((_review.Scope is null ? _review.Files : _review.ScopeFiles).FirstOrDefault(f => f.Path == path) ?? _review.Files.FirstOrDefault(f => f.Path == path)) is { } file)
        {
            await _review.SelectFileAsync(file).ConfigureAwait(true);
        }

        if (position.Place is { } place && place.Path == _review.ShownPath)
        {
            _review.RequestPlaceRestore(place);
        }
    }

    /// <summary>The window chooses where the pull request opens, once, when its details first arrive.</summary>
    internal void ApplyInitialMode()
    {
        if (!ChooseModeOnOpen || _initialModeApplied || _review.Details is not { } details || _review.IsLocal)
        {
            return;
        }

        _initialModeApplied = true;
        string viewer = _review.ViewerLogin.Length > 0 ? _review.ViewerLogin : details.ViewerLogin;
        TimelineItem? mine = ViewerReviews().LastOrDefault();
        OpenContext context = new(
            _review.IsLocal,
            _review.ViewerIsAuthor,
            details.Reviewers.Any(r => FeedbackRules.SameLogin(r.Login, viewer) && r.IsRequested),
            mine is null ? null : mine.CommitSha.Length > 0 ? mine.CommitSha : details.LastReviewedIsOpen ? null : details.LastReviewedSha,
            details.HeadSha.Length > 0 ? details.HeadSha : _review.HeadSha,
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

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFeedbackComments), nameof(IsFeedbackSince), nameof(IsFeedbackConversation), nameof(IsFeedbackChecks))]
    public partial FeedbackPage FeedbackPage { get; set; }

    public bool IsFeedbackComments => FeedbackPage == FeedbackPage.Comments;

    public bool IsFeedbackSince => FeedbackPage == FeedbackPage.SinceReview;

    public bool IsFeedbackConversation => FeedbackPage == FeedbackPage.Conversation;

    public bool IsFeedbackChecks => FeedbackPage == FeedbackPage.Checks;

    partial void OnFeedbackPageChanged(FeedbackPage value)
    {
        if (value == FeedbackPage.SinceReview)
        {
            _ = LoadSinceAsync();
        }
    }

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
    public string ViewerReviewNote => _review.ViewerIsAuthor || ViewerReviews().Any() ? "" : "You haven't reviewed";

    public bool HasViewerReviewNote => ViewerReviewNote.Length > 0;

    /// <summary>"✓ 9 passed", "2 failing", "3 running".</summary>
    public string ChecksSummaryLabel => _review.Checks.Count == 0 ? "No checks"
        : _review.ChecksFailing ? string.Create(CultureInfo.InvariantCulture, $"{_review.Checks.Count(c => c.Model.State == CheckState.Failure)} failing")
        : _review.Checks.Any(c => c.Model.State == CheckState.Pending) ? string.Create(CultureInfo.InvariantCulture, $"{_review.Checks.Count(c => c.Model.State == CheckState.Pending)} running")
        : string.Create(CultureInfo.InvariantCulture, $"✓ {_review.Checks.Count} passed");

    private IEnumerable<TimelineItem> ViewerReviews() =>
        _review.Timeline.Select(t => t.Model).Where(t => t.Kind == TimelineItemKind.Review && _review.ViewerLogin.Length > 0 && FeedbackRules.SameLogin(t.Author, _review.ViewerLogin))
            .OrderBy(t => t.CreatedAt?.ToDateTimeOffset() ?? DateTimeOffset.MinValue);

    /// <summary>Someone other than the viewer and the author (and not a bot) submitted a review.</summary>
    private bool OtherPeopleReviewed() =>
        FeedbackRules.PeopleReviews(_review.Timeline.Select(t => t.Model), _review.Author).Any(r => !FeedbackRules.SameLogin(r.Author, _review.ViewerLogin));

    /// <summary>On the author's own pull request the Review tab is about replies.</summary>
    public string ReviewTabTitle => _review.ViewerIsAuthor ? "Replies" : "Review";

    public bool IsRepliesTab => _review.ViewerIsAuthor;

    public bool IsVerdictReviewTab => !_review.ViewerIsAuthor;

    /// <summary>The Review tab's comment list; on the author's own pull request only when there are comments besides replies.</summary>
    public bool ShowsCommentsSection => !_review.ViewerIsAuthor || _review.ReviewGroups.Count > 0;

    /// <summary>"Already reviewed by 2 people": others reviewed before the viewer, who hasn't opened Feedback here yet.</summary>
    public bool ShowAlreadyReviewed => _review.CanPost && !_review.ViewerIsAuthor && !FeedbackSeen && AlreadyReviewers.Count > 0;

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
                : $"{count} waiting on {_review.Author}{looks}. Reading them first avoids saying the same thing twice.";
        }
    }

    /// <summary>New commits: what changed since each comment is worked out against the head, so ask again.</summary>
    internal void RecheckThreadChanges()
    {
        _changesSignature = "";
        RequestThreadChanges();
    }

    /// <summary>For properties that read the review's own state (the viewer, the checks, local or not).</summary>
    internal void Raise(string propertyName) => OnPropertyChanged(propertyName);

    /// <summary>Asks the engine which threads later commits changed, when the threads or the head moved since the last ask.</summary>
    internal void RequestThreadChanges()
    {
        if (_review.IsLocal || _review.Threads.Count == 0)
        {
            return;
        }

        string signature = _review.HeadSha + "|" + string.Join(",", _review.Threads.Select(t => t.Id + ":" + t.Model.OriginalCommitSha));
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
            ThreadChanges changes = await _source.GetThreadChangesAsync(_review.Ref, _lifetime).ConfigureAwait(true);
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
        catch (EngineUnavailableException)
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

    internal void Reset()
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
