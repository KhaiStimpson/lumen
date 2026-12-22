using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.Input;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>Comment anywhere: a line or range, either side, added to the review or posted at once.</summary>
public sealed partial class PullRequestViewModel
{
    private int _draftIds;

    internal string NextDraftId() => string.Create(CultureInfo.InvariantCulture, $"draft:{++_draftIds}");

    public ObservableCollection<CommentDraftViewModel> Drafts { get; } = [];

    /// <summary>Asks the view to focus a draft's composer once its card exists.</summary>
    public event EventHandler<CommentDraftViewModel>? DraftOpened;

    public CommentDraftViewModel? FindDraft(string cardId) => Drafts.FirstOrDefault(d => d.Id == cardId);

    /// <summary>
    /// Opens a composer under a line (or the end of a range) of the shown file. Lines outside the diff are refused,
    /// as GitHub would; an existing draft at the same place is reopened rather than duplicated.
    /// </summary>
    public CommentDraftViewModel? StartLineComment(LineSide side, int line, int? startLine = null)
    {
        if (IsSourceView)
        {
            Toast = "This file isn't part of the change, so there's nothing to comment on here.";
            return null;
        }

        if (SelectedFile is not { } file || CurrentDiff is not { } diff || !ScopeEndsAtHead)
        {
            Toast = !ScopeEndsAtHead ? "Comments attach to the latest commit: show all changes or a range ending at the head first." : null;
            return null;
        }

        if (!diff.Contains(side, line) || (startLine is { } start && !diff.Contains(side, start)))
        {
            Toast = "That line isn't part of the diff, so GitHub can't attach a comment there.";
            return null;
        }

        CommentDraftViewModel? existing = Drafts.FirstOrDefault(d => d.Path == file.Path && d.Side == side && d.Line == Math.Max(line, startLine ?? line));
        if (existing is not null)
        {
            DraftOpened?.Invoke(this, existing);
            return existing;
        }

        CommentDraftViewModel draft = new(
            NextDraftId(),
            file.Path,
            side,
            line,
            startLine,
            LinesText(file.Path, Math.Min(line, startLine ?? line), Math.Max(line, startLine ?? line), side));
        Drafts.Add(draft);
        RebuildCurrentDiff();
        DraftOpened?.Invoke(this, draft);
        return draft;
    }

    /// <summary>One side's text of lines <paramref name="from"/>..<paramref name="to"/> from the loaded diff.</summary>
    internal string? LinesText(string path, int from, int to, LineSide side = LineSide.Right)
    {
        if (!_diffCache.TryGetValue(DiffKey(path), out FileDiff? diff))
        {
            return null;
        }

        List<string> lines = diff.Hunks.SelectMany(h => h.Lines)
            .Where(l => NumberOn(side, l) >= from && NumberOn(side, l) <= to)
            .DistinctBy(l => NumberOn(side, l))
            .OrderBy(l => NumberOn(side, l))
            .Select(l => l.Text)
            .ToList();
        return lines.Count == to - from + 1 ? string.Join('\n', lines) : null;
    }

    private static int NumberOn(LineSide side, DiffLine line) => side == LineSide.Left ? line.OldNumber : line.NewNumber;

    private IEnumerable<CardAnchor> DraftAnchors(string path) =>
        Drafts.Where(d => d.Path == path && !d.IsInPane).Select(d => new CardAnchor(d.Id, d.Side, d.Line));

    /// <summary>Starts a comment on the last line of the current change (C), on the side that change is on.</summary>
    [RelayCommand]
    public void CommentOnCurrentChange()
    {
        if (CurrentDiff is not { Changes.Count: > 0 } diff)
        {
            return;
        }

        DiffChange change = diff.Changes[Math.Clamp(_currentChange, 0, diff.Changes.Count - 1)];
        List<DiffRow> rows = diff.Rows.Skip(change.StartLine - 1).Take(change.EndLine - change.StartLine + 1).ToList();
        if (rows.LastOrDefault(r => r.NewNumber > 0) is { } added)
        {
            int? first = rows.FirstOrDefault(r => r.NewNumber > 0)?.NewNumber;
            StartLineComment(LineSide.Right, added.NewNumber, first is { } f && f != added.NewNumber ? f : null);
        }
        else if (rows.LastOrDefault(r => r.OldNumber > 0) is { } removed)
        {
            StartLineComment(LineSide.Left, removed.OldNumber);
        }
    }

    [RelayCommand]
    public void CancelDraft(CommentDraftViewModel? draft)
    {
        if (draft is not null && Drafts.Remove(draft))
        {
            RebuildCurrentDiff();
        }
    }

    [RelayCommand]
    public static void SuggestChange(CommentDraftViewModel? draft)
    {
        if (draft?.SuggestionBase is not { } original)
        {
            return;
        }

        string block = $"```suggestion\n{original}\n```";
        draft.Body = string.IsNullOrWhiteSpace(draft.Body) ? block : $"{draft.Body.TrimEnd()}\n\n{block}";
    }

    [RelayCommand]
    public static void TogglePreview(CommentDraftViewModel? draft)
    {
        if (draft is not null)
        {
            draft.IsPreview = !draft.IsPreview;
        }
    }

    /// <summary>Ctrl+Enter: adds the comment to the pending review on GitHub (started if needed).</summary>
    [RelayCommand]
    public async Task AddDraftToReviewAsync(CommentDraftViewModel? draft)
    {
        if (draft is null || draft.IsBusy || string.IsNullOrWhiteSpace(draft.Body))
        {
            return;
        }

        draft.IsBusy = true;
        draft.Error = null;
        try
        {
            PendingReview pending = await _source.AddPendingCommentAsync(
                new AddPendingCommentRequest
                {
                    PullRequest = Ref,
                    Path = draft.Path,
                    Side = ToProto(draft.Side),
                    Line = draft.Line,
                    StartLine = draft.StartLine ?? 0,
                    StartSide = ToProto(draft.Side),
                    Body = draft.Body.Trim(),
                },
                _lifetime.Token).ConfigureAwait(true);
            ApplyPendingReview(pending);
            Drafts.Remove(draft);
            RebuildCurrentDiff();
            Toast = PendingToast;
        }
        catch (RpcException ex)
        {
            draft.Error = ex.Status.Detail;
        }
        finally
        {
            draft.IsBusy = false;
        }
    }

    /// <summary>Ctrl+Shift+Enter: posts the comment on its own, at once.</summary>
    [RelayCommand]
    public async Task PostDraftNowAsync(CommentDraftViewModel? draft)
    {
        if (draft is null || draft.IsBusy || string.IsNullOrWhiteSpace(draft.Body))
        {
            return;
        }

        draft.IsBusy = true;
        draft.Error = null;
        try
        {
            PostReviewCommentReply reply = await _source.PostCommentAsync(
                new PostReviewCommentRequest
                {
                    PullRequest = Ref,
                    Path = draft.Path,
                    Side = ToProto(draft.Side),
                    Line = draft.Line,
                    StartLine = draft.StartLine ?? 0,
                    StartSide = ToProto(draft.Side),
                    Body = draft.Body.Trim(),
                },
                _lifetime.Token).ConfigureAwait(true);
            Drafts.Remove(draft);
            RebuildCurrentDiff();
            Toast = PostedToast(reply);
        }
        catch (RpcException ex)
        {
            draft.Error = ex.Status.Detail;
        }
        finally
        {
            draft.IsBusy = false;
        }
    }

    private string PendingToast => PendingComments.Count == 1
        ? "Added to your review · 1 pending comment (R)"
        : string.Create(CultureInfo.InvariantCulture, $"Added to your review · {PendingComments.Count} pending comments (R)");

    private string PostedToast(PostReviewCommentReply reply)
    {
        if (reply.AddedToPendingReview)
        {
            ApplyPendingReview(reply.PendingReview);
            return "You have a pending review, so GitHub added it there. Submit the review to publish it.";
        }

        return "Comment posted to GitHub";
    }

    private static Contracts.DiffSide ToProto(LineSide side) => side == LineSide.Left ? Contracts.DiffSide.Left : Contracts.DiffSide.Right;

    private static LineSide FromProto(Contracts.DiffSide side) => side == Contracts.DiffSide.Left ? LineSide.Left : LineSide.Right;
}
