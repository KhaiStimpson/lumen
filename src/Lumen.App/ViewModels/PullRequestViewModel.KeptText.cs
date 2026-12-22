using System.Globalization;
using Grpc.Core;
using Lumen.App.Diff;
using Lumen.App.Services;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

/// <summary>
/// Comments and replies typed but not sent, carried across a reload. A comment goes back to its line, found again by
/// its text when the line moved; one whose line is gone moves to the conversation's comment box, with a note.
/// </summary>
public sealed partial class PullRequestViewModel
{
    private readonly List<CommentDraftViewModel> _keptDrafts = [];
    private readonly Dictionary<string, string> _keptReplies = new(StringComparer.Ordinal);

    private void KeepUnsentText()
    {
        _keptDrafts.AddRange(Drafts.Where(d => d.Body.Trim().Length > 0));
        foreach (ThreadViewModel thread in Threads.Where(t => t.ReplyDraft.Trim().Length > 0))
        {
            _keptReplies[thread.Id] = thread.ReplyDraft;
        }
    }

    private void RestoreReplies()
    {
        foreach (ThreadViewModel thread in Threads)
        {
            if (_keptReplies.Remove(thread.Id, out string? reply) && thread.ReplyDraft.Length == 0)
            {
                thread.ReplyDraft = reply;
            }
        }
    }

    private async Task RestoreDraftsAsync()
    {
        CancellationToken reload = _watchCts.Token;
        int moved = 0;
        while (_keptDrafts.Count > 0)
        {
            CommentDraftViewModel kept = _keptDrafts[0];
            FileDiff? diff = await DiffForDraftAsync(kept.Path, reload).ConfigureAwait(true);
            if (reload.IsCancellationRequested || _lifetime.IsCancellationRequested)
            {
                // Another reload has begun: what is left waits for its snapshot.
                return;
            }

            _keptDrafts.RemoveAt(0);
            if (diff is not null && LineFor(kept, diff) is { } line)
            {
                int? start = kept.StartLine is { } from ? line - (kept.Line - from) : null;
                Drafts.Add(new CommentDraftViewModel(kept.Id, kept.Path, kept.Side, line, start, kept.SuggestionBase) { Body = kept.Body, IsInPane = kept.IsInPane });
                continue;
            }

            string place = string.Create(CultureInfo.InvariantCulture, $"On {kept.Path} line {kept.Line}:");
            string text = $"{place}\n{kept.Body}";
            IssueCommentDraft = IssueCommentDraft.Trim().Length == 0 ? text : $"{IssueCommentDraft.TrimEnd()}\n\n{text}";
            moved++;
        }

        if (moved > 0)
        {
            Toast = moved == 1
                ? "A comment you were writing lost its line, so its text is in the Conversation comment box."
                : string.Create(CultureInfo.InvariantCulture, $"{moved} comments you were writing lost their lines, so their text is in the Conversation comment box.");
        }

        if (SelectedFile is { } selected && Drafts.Any(d => d.Path == selected.Path))
        {
            RebuildCurrentDiff();
        }
    }

    private async Task<FileDiff?> DiffForDraftAsync(string path, CancellationToken reload)
    {
        if (Files.All(f => f.Path != path))
        {
            return null;
        }

        string key = DiffKey(path);
        if (_diffCache.TryGetValue(key, out FileDiff? diff))
        {
            return diff;
        }

        using CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, reload);
        try
        {
            diff = await _source.GetFileDiffAsync(DiffRequest(path), linked.Token).ConfigureAwait(true);
        }
        catch (Exception ex) when (ex is RpcException or EngineUnavailableException or OperationCanceledException)
        {
            return null;
        }

        if (!linked.IsCancellationRequested)
        {
            _diffCache[key] = diff;
        }

        return diff;
    }

    /// <summary>The line a kept comment belongs on now: the nearest with the same text, else its old number when no text was kept.</summary>
    private static int? LineFor(CommentDraftViewModel kept, FileDiff diff)
    {
        List<DiffLine> lines = [.. diff.Hunks.SelectMany(h => h.Lines)];
        if (kept.SuggestionBase is not { } text)
        {
            return lines.Any(l => (kept.Side == LineSide.Left ? l.OldNumber : l.NewNumber) == kept.Line) ? kept.Line : null;
        }

        string[] wanted = text.Split('\n');
        Dictionary<int, string> head = lines.Where(l => l.NewNumber > 0).DistinctBy(l => l.NewNumber).ToDictionary(l => l.NewNumber, l => l.Text);
        return head.Keys
            .Where(end => wanted.Index().All(w => head.TryGetValue(end - wanted.Length + 1 + w.Index, out string? line) && line == w.Item))
            .OrderBy(end => Math.Abs(end - kept.Line))
            .Select(end => (int?)end)
            .FirstOrDefault();
    }
}
