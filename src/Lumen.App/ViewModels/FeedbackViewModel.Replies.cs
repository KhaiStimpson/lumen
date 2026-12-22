using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed partial class FeedbackViewModel
{
    /// <summary>The selected thread's reply, shared with its card in the diff.</summary>
    public string FeedbackPrimaryLabel => _review.ViewerIsAuthor ? "Queue reply and resolve" : "Reply";

    public bool CanResolveSelected => SelectedFeedback is { CanResolve: true } && !_review.ViewerIsAuthor;

    /// <summary>"Only you can see them until you post them from Since review" and the like, under the reply box.</summary>
    public string FeedbackReplyNote => _review.ViewerIsAuthor
        ? QueuedReplyCount switch
        {
            0 => "Replies wait in your pending review until you post them, together, from Since review or the Replies tab.",
            1 => "1 reply queued. Only you can see it until you post it from Since review.",
            var n => string.Create(CultureInfo.InvariantCulture, $"{n} replies queued. Only you can see them until you post them from Since review."),
        }
        : _review.HasPendingReview
            ? "You have a review in progress, so a reply goes into it and posts when you submit."
            : "Replies post straight away: you have no review to batch them into.";

    /// <summary>Ctrl+Enter in the reply box: the author queues and resolves, anyone else replies.</summary>
    public Task SendFeedbackReplyAsync() => _review.ViewerIsAuthor ? QueueFeedbackReplyAsync(resolve: true) : ReplyToFeedbackAsync();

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
                    PullRequest = _review.Ref,
                    Path = thread.Path,
                    Side = thread.Model.Side,
                    Line = thread.Model.Line > 0 ? thread.Model.Line : thread.Model.OriginalLine,
                    Body = thread.ReplyDraft.Trim(),
                    ReplyToThreadId = thread.Id,
                },
                _lifetime).ConfigureAwait(true);
            if (resolve)
            {
                _resolveIntents.Add(thread.Id);
            }
            else
            {
                _resolveIntents.Remove(thread.Id);
            }

            thread.ReplyDraft = "";
            _review.ApplyPendingReview(pending);
            _review.Toast = resolve ? "Reply queued; the thread resolves when you post your replies" : "Reply queued in your pending review";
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

        if (!_review.HasPendingReview)
        {
            await _review.ReplyAsync(item.Thread).ConfigureAwait(true);
            RefreshFeedback();
            return;
        }

        ThreadViewModel thread = item.Thread;
        thread.IsBusy = true;
        thread.Error = null;
        try
        {
            _review.ApplyPendingReview(await _source.AddPendingCommentAsync(
                new AddPendingCommentRequest
                {
                    PullRequest = _review.Ref,
                    Path = thread.Path,
                    Side = thread.Model.Side,
                    Line = thread.Model.Line > 0 ? thread.Model.Line : thread.Model.OriginalLine,
                    Body = thread.ReplyDraft.Trim(),
                    ReplyToThreadId = thread.Id,
                },
                _lifetime).ConfigureAwait(true));
            thread.ReplyDraft = "";
            _review.Toast = "Reply added to your pending review";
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

        if (_review.ViewerIsAuthor && item.IsReplyQueued)
        {
            if (!_resolveIntents.Remove(item.Id))
            {
                _resolveIntents.Add(item.Id);
            }

            _review.Toast = _resolveIntents.Contains(item.Id) ? "Resolves when your replies post" : "Won't resolve when your replies post";
            RefreshFeedback();
            return;
        }

        if (!item.CanResolve)
        {
            _review.Toast = "You can't resolve this thread on GitHub.";
            return;
        }

        await _review.ResolveAsync(item.Thread).ConfigureAwait(true);
        RefreshFeedback();
    }

    /// <summary>Threads to resolve after the review posts: the "and resolve" replies still queued.</summary>
    internal List<string> QueuedResolves() =>
        [.. _resolveIntents.Where(id => _review.PendingComments.Any(c => c.Model.IsReply && c.Model.ThreadId == id))];

    /// <summary>People who already reviewed (bots can't be asked).</summary>
    public IReadOnlyList<string> RerequestCandidates => [.. FeedbackRules.PeopleReviews(_review.Timeline.Select(t => t.Model), _review.Author)
        .Select(r => r.Author).Distinct(StringComparer.OrdinalIgnoreCase)];

    public bool CanRerequest => _review.ViewerIsAuthor && RerequestCandidates.Count > 0;

    [RelayCommand]
    public Task RerequestAsync(string? login) => RerequestAsync(login is { Length: > 0 } one ? [one] : RerequestCandidates.ToList());

    private async Task RerequestAsync(List<string> logins)
    {
        if (logins.Count == 0)
        {
            return;
        }

        try
        {
            RequestReviewersReply reply = await _source.RequestReviewersAsync(_review.Ref, logins, _lifetime).ConfigureAwait(true);
            ApplyReviewers(reply.Reviewers);
            _review.Toast = $"Asked {Names(logins)} to review again";
        }
        catch (RpcException ex)
        {
            _review.Toast = ex.StatusCode == StatusCode.PermissionDenied ? $"Couldn't re-request review: {ex.Status.Detail}" : $"Couldn't re-request review: {ex.Status.Detail}";
        }
    }

    private void ApplyReviewers(IEnumerable<Reviewer> reviewers)
    {
        List<Reviewer> list = reviewers.ToList();
        if (_review.Details is { } details)
        {
            details.Reviewers.Clear();
            details.Reviewers.AddRange(list);
        }

        _reviewerModels = list;
        _review.Reviewers.ReplaceWith(list.Select(r => new ReviewerViewModel(r)));
        RefreshFeedback();
    }

    internal static string Names(List<string> logins) => logins.Count switch
    {
        0 => "",
        1 => logins[0],
        2 => $"{logins[0]} and {logins[1]}",
        _ => string.Join(", ", logins.Take(logins.Count - 1)) + " and " + logins[^1],
    };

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
            PullRequestViewModel.EditPending(queued);
        }
    }

    /// <summary>The author's queued reply on the selected thread, shown (and editable) in the inspector.</summary>
    public PendingCommentViewModel? SelectedQueuedReply => SelectedFeedback is { } item
        ? _review.PendingComments.FirstOrDefault(c => c.Model.IsReply && c.Model.ThreadId == item.Id)
        : null;

    public bool HasSelectedQueuedReply => SelectedQueuedReply is not null;

    /// <summary>The reply box shows unless the author already queued one (they edit that instead).</summary>
    public bool ShowsFeedbackReplyBox => SelectedFeedback is { Thread.CanReply: true } && !HasSelectedQueuedReply;

    /// <summary>"Queue reply" (without resolving) is the author's second button.</summary>
    public bool ShowsQueueReply => _review.ViewerIsAuthor && ShowsFeedbackReplyBox;

    public int QueuedReplyCount => _review.PendingComments.Count(c => c.Model.IsReply);

    public bool HasQueuedReplies => QueuedReplyCount > 0;

    /// <summary>The Replies tab's re-request choices: people who already reviewed.</summary>
    public ObservableCollection<RerequestChoiceViewModel> RerequestChoices { get; } = [];

    /// <summary>"Post 2 replies" or "Post 2 replies and re-request priya-n", from the Replies tab's choices.</summary>
    public string PostRepliesLabel
    {
        get
        {
            List<string> chosen = RerequestChoices.Where(c => c.IsChecked).Select(c => c.Login).ToList();
            string what = _review.PendingComments.Count == QueuedReplyCount ? RepliesWord(QueuedReplyCount)
                : _review.PendingComments.Count == 1 ? "1 comment" : string.Create(CultureInfo.InvariantCulture, $"{_review.PendingComments.Count} comments");
            return chosen.Count == 0 ? $"Post {what}" : $"Post {what} and re-request {Names(chosen)}";
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFollowUpError))]
    public partial string? FollowUpError { get; internal set; }

    public bool HasFollowUpError => FollowUpError is not null;

    private void BuildReplies()
    {
        QueuedReplies.ReplaceWith(_review.PendingComments.Where(c => c.Model.IsReply).Select(c => new QueuedReplyViewModel(c, _resolveIntents.Contains(c.Model.ThreadId))));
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
            && !FeedbackRules.SameLogin(r.Login, _review.ViewerLogin)));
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
        if (_review.PendingComments.Count == 0)
        {
            if (reviewers.Count > 0)
            {
                await RerequestAsync([.. reviewers]).ConfigureAwait(true);
                return true;
            }

            _review.Toast = "No replies queued yet.";
            return false;
        }

        return await _review.SubmitAsync(ReviewEvent.Comment, reviewers).ConfigureAwait(true);
    }

    /// <summary>The "and resolve" intents went out with the review that posted the replies.</summary>
    internal void ClearResolveIntents() => _resolveIntents.Clear();
}
