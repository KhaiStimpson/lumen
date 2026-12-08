using Lumen.Domain;

namespace Lumen.Engine.Sessions;

/// <summary>Whether the lines a review thread was written on changed after its commit, and the lines then and now.</summary>
public sealed record ThreadChange(
    string ThreadId,
    bool Changed,
    string? CommitSha,
    string? CommitHeadline,
    IReadOnlyList<DiffLine> Lines,
    bool HistoryRewritten);

/// <summary>
/// Works out from git whether a later commit of a pull request edited or removed the lines a review thread was written
/// on: the thread's range is carried through each commit's diff of its file, oldest first, until a commit touches it.
/// </summary>
public static class ThreadChangeFinder
{
    /// <summary>Unchanged lines shown either side of the thread's range.</summary>
    private const int ContextLines = 2;

    /// <summary>At most this many replacement lines are shown, so a rewrite of the whole file stays a short excerpt.</summary>
    private const int MaxAddedLines = 20;

    public static async Task<ThreadChange> FindAsync(IPullRequestCheckout checkout, ReviewThread thread, string headSha, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(checkout);
        ArgumentNullException.ThrowIfNull(thread);

        // A comment on the base side sits on lines the pull request removed; its later commits can't change the base.
        if (thread.Side == DiffSide.Left || thread.OriginalLine is not ({ } end and > 0) || thread.OriginalCommitSha is not { Length: > 0 } original)
        {
            return new ThreadChange(thread.Id, false, null, null, [], false);
        }

        var start = thread.OriginalStartLine is { } first and > 0 && first <= end ? first : end;
        var path = thread.Path;

        if (!await checkout.EnsureCommitAsync(original, ct).ConfigureAwait(false))
        {
            // Force-pushed away: compare what GitHub kept of the lines (the end of the thread's diff hunk) with the head.
            var written = WrittenLines(thread.DiffHunk, end - start + 1);
            var head = await checkout.ReadFileAtAsync(headSha, path, ct).ConfigureAwait(false);
            var gone = head is null ? written is not null : written is not null && !ContainsBlock(SplitLines(head), written);
            return new ThreadChange(thread.Id, gone, null, null, [], true);
        }

        var originalText = await checkout.ReadFileAtAsync(original, path, ct).ConfigureAwait(false);
        if (string.Equals(original, headSha, StringComparison.OrdinalIgnoreCase))
        {
            return new ThreadChange(thread.Id, false, null, null, originalText is null ? [] : Excerpt(SplitLines(originalText), [], start, end), false);
        }

        var direct = FileChangeIn(await checkout.GetRangeDiffAsync(original, headSha, false, [path], ct).ConfigureAwait(false), path)
            ?? new FileChange([], false);
        IReadOnlyList<DiffLine> lines = originalText is null ? [] : Excerpt(SplitLines(originalText), direct.Hunks, start, end);

        if (!await checkout.IsAncestorAsync(original, headSha, ct).ConfigureAwait(false))
        {
            // History was rewritten but the old commit is still fetchable: compare the file contents directly.
            return new ThreadChange(thread.Id, direct.Gone || MapRange(direct.Hunks, start, end) is null, null, null, lines, true);
        }

        var commits = await checkout.ListCommitsAsync(original, headSha, ct).ConfigureAwait(false);
        var previous = original;
        var range = (Start: start, End: end);
        foreach (var commit in commits)
        {
            var change = FileChangeIn(await checkout.GetRangeDiffAsync(previous, commit.Sha, false, [path], ct).ConfigureAwait(false), path);
            if (change is not null)
            {
                if (change.Gone || MapRange(change.Hunks, range.Start, range.End) is not { } mapped)
                {
                    return new ThreadChange(thread.Id, true, commit.Sha, commit.Headline, lines, false);
                }

                range = mapped;
            }

            previous = commit.Sha;
        }

        // Changed and changed back, or the commits couldn't be listed: judge by the diff to the head.
        var net = direct.Gone || MapRange(direct.Hunks, start, end) is null;
        return new ThreadChange(thread.Id, net && commits.Count == 0, null, null, lines, false);
    }

    /// <summary>One file's hunks in a diff; Gone when the file was deleted (or moved, which a one-path diff sees as deleted).</summary>
    internal sealed record FileChange(IReadOnlyList<DiffHunk> Hunks, bool Gone);

    internal static FileChange? FileChangeIn(string diff, string path)
    {
        var file = UnifiedDiffParser.Parse(diff).FirstOrDefault(f => f.Path == path || f.OldPath == path);
        return file is null ? null : new FileChange(file.Hunks, file.Kind == FileChangeKind.Deleted || file.Path != path);
    }

    /// <summary>
    /// Where the old-side lines <paramref name="start"/>..<paramref name="end"/> stand after the diff, or null when the
    /// diff removes one of them or inserts lines between them.
    /// </summary>
    internal static (int Start, int End)? MapRange(IReadOnlyList<DiffHunk> hunks, int start, int end)
    {
        foreach (var hunk in hunks)
        {
            var lastOld = hunk.OldCount == 0 ? hunk.OldStart : hunk.OldStart - 1;
            foreach (var line in hunk.Lines)
            {
                switch (line.Kind)
                {
                    case DiffLineKind.Removed when line.OldNumber is { } old && old >= start && old <= end:
                        return null;
                    case DiffLineKind.Added when lastOld >= start && lastOld < end:
                        return null;
                    case DiffLineKind.Removed or DiffLineKind.Context when line.OldNumber is { } old:
                        lastOld = old;
                        break;
                }
            }
        }

        return (MapLine(hunks, start), MapLine(hunks, end));
    }

    /// <summary>The new number of an old line the diff keeps.</summary>
    private static int MapLine(IReadOnlyList<DiffHunk> hunks, int old)
    {
        var offset = 0;
        foreach (var hunk in hunks)
        {
            var oldStart = hunk.OldCount == 0 ? hunk.OldStart + 1 : hunk.OldStart;
            if (old < oldStart)
            {
                break;
            }

            if (old < oldStart + hunk.OldCount)
            {
                return hunk.Lines.FirstOrDefault(l => l.Kind == DiffLineKind.Context && l.OldNumber == old)?.NewNumber ?? old + offset;
            }

            var newStart = hunk.NewCount == 0 ? hunk.NewStart + 1 : hunk.NewStart;
            offset = newStart + hunk.NewCount - (oldStart + hunk.OldCount);
        }

        return old + offset;
    }

    /// <summary>
    /// The thread's lines and a little either side, as written on, with whatever the diff to the head removed or added
    /// in their place: removed and added lines where it changed them, context lines where it didn't.
    /// </summary>
    internal static IReadOnlyList<DiffLine> Excerpt(IReadOnlyList<string> original, IReadOnlyList<DiffHunk> hunks, int start, int end)
    {
        var from = Math.Max(1, start - ContextLines);
        var to = Math.Min(original.Count, end + ContextLines);
        if (to < from)
        {
            return [];
        }

        var excerpt = new List<DiffLine>();
        var added = 0;
        var next = 1;
        var offset = 0;

        void Gap(int upTo)
        {
            for (; next < upTo; next++)
            {
                if (next >= from && next <= to)
                {
                    excerpt.Add(new DiffLine(DiffLineKind.Context, next, next + offset, original[next - 1]));
                }
            }
        }

        foreach (var hunk in hunks)
        {
            var oldStart = hunk.OldCount == 0 ? hunk.OldStart + 1 : hunk.OldStart;
            Gap(oldStart);
            var lastOld = oldStart - 1;
            foreach (var line in hunk.Lines)
            {
                if (line.Kind == DiffLineKind.Added)
                {
                    var touchesThread = lastOld >= start - 1 && lastOld <= end;
                    var insideWindow = lastOld >= from && lastOld < to;
                    if ((touchesThread || insideWindow) && added++ < MaxAddedLines)
                    {
                        excerpt.Add(line);
                    }
                }
                else if (line.OldNumber is { } old)
                {
                    lastOld = old;
                    if (old >= from && old <= to)
                    {
                        excerpt.Add(line);
                    }
                }
            }

            next = oldStart + hunk.OldCount;
            var newStart = hunk.NewCount == 0 ? hunk.NewStart + 1 : hunk.NewStart;
            offset = newStart + hunk.NewCount - next;
        }

        Gap(to + 1);
        return excerpt;
    }

    /// <summary>The last <paramref name="count"/> head-side lines of a GitHub diff hunk: the lines a thread was written on.</summary>
    internal static IReadOnlyList<string>? WrittenLines(string? diffHunk, int count)
    {
        if (string.IsNullOrEmpty(diffHunk))
        {
            return null;
        }

        var lines = SplitLines(diffHunk)
            .Where(l => !l.StartsWith("@@", StringComparison.Ordinal) && l.Length > 0 && l[0] is ' ' or '+')
            .Select(l => l[1..])
            .ToList();
        return lines.Count == 0 ? null : lines.Skip(Math.Max(0, lines.Count - count)).ToList();
    }

    private static bool ContainsBlock(List<string> text, IReadOnlyList<string> block)
    {
        for (var i = 0; i + block.Count <= text.Count; i++)
        {
            var match = true;
            for (var j = 0; j < block.Count && match; j++)
            {
                match = string.Equals(text[i + j].TrimEnd(), block[j].TrimEnd(), StringComparison.Ordinal);
            }

            if (match)
            {
                return true;
            }
        }

        return false;
    }

    private static List<string> SplitLines(string text)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }
}
