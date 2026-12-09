using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public sealed partial class PendingCommentViewModel(PendingComment comment) : ObservableObject
{
    public PendingComment Model { get; } = comment;

    public string Id => Model.Id;

    public string Path => Model.Path;

    public string FileName => System.IO.Path.GetFileName(Model.Path);

    public LineSide Side => Model.Side == Contracts.DiffSide.Left ? LineSide.Left : LineSide.Right;

    public int Line => Model.Line;

    public string LocationLabel => (Model.StartLine > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{FileName}:{Model.StartLine}–{Model.Line}")
            : string.Create(CultureInfo.InvariantCulture, $"{FileName}:{Model.Line}"))
        + (Model.IsReply ? " · reply" : "");

    public string Body => Model.Body;

    /// <summary>Nit, Question or Must fix, read from the start of the comment.</summary>
    public ReviewLabel Label => ReviewLabels.Read(Model.Body).Label;

    public string LabelText => ReviewLabels.Text(Label);

    public bool HasLabel => Label != ReviewLabel.None;

    public bool IsMustFix => Label == ReviewLabel.MustFix;

    public bool IsQuestion => Label == ReviewLabel.Question;

    public bool IsNit => Label == ReviewLabel.Nit;

    /// <summary>The comment without its label, which the pill already shows.</summary>
    public string Text => ReviewLabels.Read(Model.Body).Remainder;

    /// <summary>The comment as plain text (no Markdown syntax), for previews too small to render it.</summary>
    public string Preview => MarkdownText.Plain(Text);

    /// <summary>The first line of the comment, as plain text, for one-line lists.</summary>
    public string Headline => Preview.Split('\n', 2)[0].Trim() is { Length: > 0 } first ? first : LocationLabel;

    /// <summary>The code line it is on ("+ var payload = …"), when that file's diff is loaded; empty otherwise.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasQuote), nameof(IsAddedQuote))]
    public partial string Quote { get; set; } = "";

    public bool HasQuote => Quote.Length > 0;

    public bool IsAddedQuote => Quote.StartsWith('+');

    /// <summary>The caret is in the member (or on the line) it is on.</summary>
    [ObservableProperty]
    public partial bool IsAtCaret { get; set; }

    [ObservableProperty]
    public partial bool IsEditing { get; set; }

    [ObservableProperty]
    public partial string EditBody { get; set; } = comment.Body;

    [ObservableProperty]
    public partial bool IsBusy { get; set; }
}

/// <summary>
/// Submit a review: the pending review on GitHub, the right pane's Review tab, and Comment / Approve / Request changes.
/// Submitting goes through the submit dialog (PullRequestViewModel.ReviewPane.cs); the commands here post at once and
/// stay for the palette and the tests.
/// </summary>
public sealed partial class PullRequestViewModel
{
    public ObservableCollection<PendingCommentViewModel> PendingComments { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasPendingReview))]
    public partial string PendingReviewId { get; private set; } = "";

    public bool HasPendingReview => PendingReviewId.Length > 0;

    public string TrayLabel => PendingComments.Count switch
    {
        0 => "Review",
        1 => "Review · 1 pending",
        var n => string.Create(CultureInfo.InvariantCulture, $"Review · {n} pending"),
    };

    /// <summary>The pending comments' count for the Review tab's badge.</summary>
    public string PendingCountLabel => PendingComments.Count.ToString(CultureInfo.InvariantCulture);

    public bool HasPendingComments => PendingComments.Count > 0;

    /// <summary>
    /// The Review tab is showing (R). Setting it opens the right pane on the Review tab; clearing it goes back to the
    /// Dossier.
    /// </summary>
    public bool IsTrayOpen
    {
        get => IsRightPaneOpen && PaneTab == PaneTab.Review;
        set
        {
            if (value)
            {
                IsRightPaneOpen = true;
                PaneTab = PaneTab.Review;
            }
            else if (PaneTab == PaneTab.Review)
            {
                PaneTab = PaneTab.Dossier;
            }
        }
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SummaryMarkdown), nameof(HasSummary))]
    public partial string ReviewSummary { get; set; } = "";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SubmitCommentCommand), nameof(ApproveCommand), nameof(RequestChangesCommand), nameof(ConfirmSubmitCommand))]
    public partial bool IsSubmitting { get; private set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSubmitError))]
    public partial string? SubmitError { get; private set; }

    public bool HasSubmitError => SubmitError is not null;

    /// <summary>As on GitHub, an author can only comment on their own pull request.</summary>
    public bool CanApprove => !ViewerIsAuthor;

    public string ApproveHint => ViewerIsAuthor ? "You can't approve or request changes on your own pull request." : "";

    /// <summary>R: the Review tab, or back to the Dossier when it is already showing.</summary>
    [RelayCommand]
    public void ToggleTray() => IsTrayOpen = !IsTrayOpen;

    internal void ApplyPendingReview(PendingReview review)
    {
        PendingReviewId = review.Id;
        Dictionary<string, string> editing = PendingComments.Where(c => c.IsEditing).ToDictionary(c => c.Id, c => c.EditBody, StringComparer.Ordinal);
        PendingComments.Clear();
        foreach (PendingComment comment in review.Comments)
        {
            PendingCommentViewModel item = new(comment);
            if (editing.TryGetValue(comment.Id, out string? body))
            {
                item.IsEditing = true;
                item.EditBody = body;
            }

            PendingComments.Add(item);
        }

        if (review.Body.Length > 0 && ReviewSummary.Length == 0)
        {
            ReviewSummary = review.Body;
        }

        OnPropertyChanged(nameof(TrayLabel));
        OnPropertyChanged(nameof(PendingCountLabel));
        OnPropertyChanged(nameof(HasPendingComments));
        RefreshReviewPane();
        Feedback.RefreshFeedback();
    }

    [RelayCommand]
    public Task JumpToPendingAsync(PendingCommentViewModel? comment) =>
        comment is null ? Task.CompletedTask : RevealAsync(comment.Path, comment.Side, comment.Line, Threads.FirstOrDefault(t => t.Model.Comments.Any(c => c.Id == comment.Id))?.CardId);

    [RelayCommand]
    public static void EditPending(PendingCommentViewModel? comment)
    {
        if (comment is not null)
        {
            comment.EditBody = comment.Body;
            comment.IsEditing = true;
        }
    }

    [RelayCommand]
    public static void CancelEditPending(PendingCommentViewModel? comment)
    {
        if (comment is not null)
        {
            comment.IsEditing = false;
        }
    }

    [RelayCommand]
    public async Task SavePendingAsync(PendingCommentViewModel? comment)
    {
        if (comment is null || comment.IsBusy || string.IsNullOrWhiteSpace(comment.EditBody))
        {
            return;
        }

        comment.IsBusy = true;
        try
        {
            comment.IsEditing = false;
            ApplyPendingReview(await _source.UpdatePendingCommentAsync(Ref, comment.Id, comment.EditBody.Trim(), _lifetime.Token).ConfigureAwait(true));
        }
        catch (RpcException ex)
        {
            comment.IsEditing = true;
            SubmitError = ex.Status.Detail;
        }
        finally
        {
            comment.IsBusy = false;
        }
    }

    [RelayCommand]
    public async Task DeletePendingAsync(PendingCommentViewModel? comment)
    {
        if (comment is null || comment.IsBusy)
        {
            return;
        }

        comment.IsBusy = true;
        try
        {
            ApplyPendingReview(await _source.DeletePendingCommentAsync(Ref, comment.Id, _lifetime.Token).ConfigureAwait(true));
        }
        catch (RpcException ex)
        {
            SubmitError = ex.Status.Detail;
        }
        finally
        {
            comment.IsBusy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public Task SubmitCommentAsync() => SubmitAsync(ReviewEvent.Comment);

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public Task ApproveAsync() => SubmitAsync(ReviewEvent.Approve);

    [RelayCommand(CanExecute = nameof(CanSubmit))]
    public Task RequestChangesAsync() => SubmitAsync(ReviewEvent.RequestChanges);

    private bool CanSubmit() => !IsSubmitting;

    /// <summary>Submits the pending review. Only ever on an explicit choice; a failure leaves everything in place.</summary>
    internal async Task<bool> SubmitAsync(ReviewEvent reviewEvent, IReadOnlyList<string>? requestReviewers = null)
    {
        if (reviewEvent != ReviewEvent.Comment && ViewerIsAuthor)
        {
            SubmitError = ApproveHint;
            return false;
        }

        IsSubmitting = true;
        SubmitError = null;
        Feedback.FollowUpError = null;
        try
        {
            // Replies queued "and resolve" resolve after the review posts; reviewers are asked after that.
            SubmitReviewRequest request = new() { PullRequest = Ref, Event = reviewEvent, Body = ReviewSummary.Trim() };
            request.ResolveThreadIds.AddRange(Feedback.QueuedResolves());
            request.RequestReviewers.AddRange(requestReviewers ?? []);
            int replies = Feedback.QueuedReplyCount;
            SubmitReviewReply reply = await _source.SubmitReviewAsync(request, _lifetime.Token).ConfigureAwait(true);
            ReviewSummary = "";
            Feedback.ClearResolveIntents();
            ApplyPendingReview(new PendingReview());
            IsSubmitOpen = false;
            IsTrayOpen = false;
            Toast = reviewEvent switch
            {
                ReviewEvent.Approve => "Approved on GitHub",
                ReviewEvent.RequestChanges => "Changes requested on GitHub",
                _ when ViewerIsAuthor && request.RequestReviewers.Count > 0 => $"{FeedbackViewModel.RepliesWord(replies)} posted; asked {FeedbackViewModel.Names([.. request.RequestReviewers])} to review again",
                _ when ViewerIsAuthor && replies > 0 => $"{FeedbackViewModel.RepliesWord(replies)} posted to GitHub",
                _ => "Review submitted to GitHub",
            };
            if (reply.FollowUpError.Length > 0)
            {
                Feedback.FollowUpError = $"The review posted, but then: {reply.FollowUpError}";
                Toast = Feedback.FollowUpError;
            }

            // The review is now "since last review"'s baseline.
            try
            {
                ApplyDetails(await _source.GetPullRequestDetailsAsync(Ref, refresh: true, _lifetime.Token).ConfigureAwait(true));
            }
            catch (RpcException)
            {
            }

            return true;
        }
        catch (RpcException ex)
        {
            SubmitError = ex.Status.Detail;
            return false;
        }
        finally
        {
            IsSubmitting = false;
        }
    }

    private void ResetReviewClientState()
    {
        Drafts.Clear();
        Threads.Clear();
        CurrentThread = null;
        PendingComments.Clear();
        PendingReviewId = "";
        IsSubmitOpen = false;
        OnPropertyChanged(nameof(TrayLabel));
        OnPropertyChanged(nameof(PendingCountLabel));
        OnPropertyChanged(nameof(HasPendingComments));
        RefreshReviewPane();
    }
}
