using Lumen.Domain;

namespace Lumen.Code.Flags.Scripts;

/// <summary>Where the two sides of a file differ: the runs of lines that replaced one another. Either side of a run may be empty.</summary>
internal sealed class ChangedLines
{
    private readonly List<Run> _runs = [];

    public ChangedLines(ChangedFile file)
    {
        foreach (DiffHunk hunk in file.Hunks)
        {
            // A side with no lines is numbered after the line it follows.
            int old = hunk.OldCount == 0 ? hunk.OldStart + 1 : hunk.OldStart;
            int now = hunk.NewCount == 0 ? hunk.NewStart + 1 : hunk.NewStart;
            (int oldFrom, int newFrom) = (old, now);
            foreach (DiffLine line in hunk.Lines)
            {
                switch (line.Kind)
                {
                    case DiffLineKind.Added:
                        now++;
                        break;
                    case DiffLineKind.Removed:
                        old++;
                        break;
                    case DiffLineKind.Context:
                        Close(oldFrom, old, newFrom, now);
                        (oldFrom, newFrom) = (++old, ++now);
                        break;
                }
            }

            Close(oldFrom, old, newFrom, now);
        }
    }

    /// <summary>The first run that touches these lines, or null when the change left them as they were.</summary>
    public int? RunIn(DiffSide side, int from, int to)
    {
        int at = FirstEndingAfter(side, from);
        return at < _runs.Count && Start(side, _runs[at]) <= to ? at : null;
    }

    /// <summary>The number an unchanged head line had.</summary>
    public int OldLine(int line) => FirstEndingAfter(DiffSide.Right, line) is > 0 and int next ? line - _runs[next - 1].NewTo + _runs[next - 1].OldTo : line;

    /// <summary>The changed line to show for changed head lines: the first added one, or else the first removed from them.</summary>
    public (DiffSide Side, int Line) Shown(int run, int from, int to)
    {
        for (int i = run; i < _runs.Count && _runs[i].NewFrom <= to; i++)
        {
            if (_runs[i].NewTo > _runs[i].NewFrom)
            {
                return (DiffSide.Right, Math.Max(_runs[i].NewFrom, from));
            }
        }

        return (DiffSide.Left, _runs[run].OldFrom);
    }

    /// <summary>The change nearest above an unchanged head line, or the first one: what it removed, if anything, is what kept the line from counting.</summary>
    public (DiffSide Side, int Line) Above(int line)
    {
        Run run = _runs[Math.Max(0, FirstEndingAfter(DiffSide.Right, line) - 1)];
        return run.OldTo > run.OldFrom ? (DiffSide.Left, run.OldTo - 1) : (DiffSide.Right, run.NewTo - 1);
    }

    private void Close(int oldFrom, int oldTo, int newFrom, int newTo)
    {
        if (oldTo > oldFrom || newTo > newFrom)
        {
            _runs.Add(new Run(oldFrom, oldTo, newFrom, newTo));
        }
    }

    private int FirstEndingAfter(DiffSide side, int line)
    {
        (int low, int high) = (0, _runs.Count);
        while (low < high)
        {
            int middle = (low + high) / 2;
            if ((side == DiffSide.Right ? _runs[middle].NewTo : _runs[middle].OldTo) > line)
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    private static int Start(DiffSide side, Run run) => side == DiffSide.Right ? run.NewFrom : run.OldFrom;

    /// <summary>From is the first line, To the one after the last; the same when there are none.</summary>
    private readonly record struct Run(int OldFrom, int OldTo, int NewFrom, int NewTo);
}
