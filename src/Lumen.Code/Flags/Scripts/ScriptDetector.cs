using Lumen.Domain;

namespace Lumen.Code.Flags.Scripts;

/// <summary>
/// The red flags of TypeScript, TSX and JSX, from the syntax of both sides: only what the change brought is one, not
/// what it moved within its function or put on another line.
/// </summary>
internal sealed class ScriptDetector : IRedFlagDetector
{
    public IEnumerable<RedFlag> Detect(FlagFile file, FlagContext context)
    {
        if (file.HeadScript is not { } head)
        {
            return [];
        }

        ChangedLines changed = new(file.File);
        HashSet<(FlagKind, int)> unchanged = [];
        Dictionary<(FlagKind, string, string), Stack<(int Run, ScriptFinding Finding)>> same = [];
        Dictionary<(int, FlagKind, string), int> alike = [];
        foreach (ScriptFinding was in file.BaseScript is { } tree ? ScriptFindings.In(tree, file.Path) : [])
        {
            if (changed.RunIn(DiffSide.Left, was.From, was.To) is not { } run)
            {
                unchanged.Add((was.Kind, was.From));
                continue;
            }

            if (!same.TryGetValue((was.Kind, was.Member, was.Key), out Stack<(int, ScriptFinding)>? these))
            {
                same[(was.Kind, was.Member, was.Key)] = these = new();
            }

            these.Push((run, was));
            Count(run, was, was.Count);
        }

        // A side with errors may have lost anything, so there only the lines that changed say what is new.
        bool isWhole = head is { HasErrors: false } && file.BaseScript is { HasErrors: false };
        List<RedFlag> flags = [];
        List<(int Run, ScriptFinding Finding)> left = [];
        foreach (ScriptFinding now in ScriptFindings.In(head, file.Path))
        {
            if (changed.RunIn(DiffSide.Right, now.From, now.To) is { } run)
            {
                if (same.TryGetValue((now.Kind, now.Member, now.Key), out Stack<(int Run, ScriptFinding Finding)>? these) && these.TryPop(out (int Run, ScriptFinding Finding) was))
                {
                    Count(was.Run, was.Finding, -was.Finding.Count);
                }
                else
                {
                    left.Add((run, now));
                }
            }
            else if (isWhole && !unchanged.Contains((now.Kind, changed.OldLine(now.From))))
            {
                // The same line, but it did nothing before: the comment around it was taken away.
                flags.Add(Flag(file, now, changed.Above(now.From)));
            }
        }

        foreach ((int run, ScriptFinding now) in left)
        {
            if (now.Alike is null || alike.GetValueOrDefault((run, now.Kind, now.Alike)) < now.Count)
            {
                flags.Add(Flag(file, now, changed.Shown(run, now.From, now.To)));
            }

            Count(run, now, -now.Count);
        }

        return flags;

        void Count(int run, ScriptFinding finding, int by)
        {
            if (finding.Alike is { } kind)
            {
                alike[(run, finding.Kind, kind)] = alike.GetValueOrDefault((run, finding.Kind, kind)) + by;
            }
        }
    }

    private static RedFlag Flag(FlagFile file, ScriptFinding finding, (DiffSide Side, int Line) at) =>
        new(finding.Kind, file.Path, at.Side, at.Line, finding.Message) { Member = finding.Member, NormalisedLine = finding.Identity };
}
