using Lumen.Domain;

namespace Lumen.Code.Flags.Scripts;

/// <summary>Where a file's new side was changed: the lines added, and the places lines were removed from.</summary>
internal sealed class ChangedLines
{
    private readonly List<int> _added = [];

    /// <summary>The head line before what was removed, and the first removed line's own number, in order.</summary>
    private readonly List<(int After, int Old)> _removed = [];

    public ChangedLines(ChangedFile file)
    {
        foreach (DiffHunk hunk in file.Hunks)
        {
            // A hunk with no new lines is numbered after the line it follows.
            int last = hunk.NewCount == 0 ? hunk.NewStart : hunk.NewStart - 1;
            foreach (DiffLine line in hunk.Lines)
            {
                if (line.NewNumber is { } number)
                {
                    last = number;
                    if (line.Kind == DiffLineKind.Added)
                    {
                        _added.Add(number);
                    }
                }
                else if (line.Kind == DiffLineKind.Removed && line.OldNumber is { } old)
                {
                    _removed.Add((last, old));
                }
            }
        }
    }

    public bool IsTouched(ScriptFinding finding) => FirstAdded(finding) is not null || FirstRemoved(finding) is not null;

    /// <summary>The changed line of a touched finding to show it at.</summary>
    public (DiffSide Side, int Line) In(ScriptFinding finding) =>
        FirstAdded(finding) is { } added ? (DiffSide.Right, added)
        : FirstRemoved(finding) is { } removed ? (DiffSide.Left, removed)
        : (DiffSide.Right, finding.From);

    private int? FirstAdded(ScriptFinding finding)
    {
        int at = _added.BinarySearch(finding.From);
        at = at < 0 ? ~at : at;
        return at < _added.Count && _added[at] <= finding.To ? _added[at] : null;
    }

    private int? FirstRemoved(ScriptFinding finding)
    {
        int at = _removed.BinarySearch((finding.From, 0));
        at = at < 0 ? ~at : at;
        return at < _removed.Count && _removed[at].After < finding.To ? _removed[at].Old : null;
    }
}
