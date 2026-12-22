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
        List<ScriptFinding> now = ScriptFindings.In(head, file.Path);
        ILookup<bool, ScriptFinding> byChange = now.ToLookup(changed.IsTouched);
        Dictionary<(FlagKind, string, string), int> before = [];
        Dictionary<(FlagKind, string), int> counted = [];
        foreach (ScriptFinding finding in file.BaseScript is { } tree ? ScriptFindings.In(tree, file.Path) : [])
        {
            before[Same(finding)] = before.GetValueOrDefault(Same(finding)) + 1;
            if (finding.IsCounted)
            {
                counted[(finding.Kind, finding.Member)] = counted.GetValueOrDefault((finding.Kind, finding.Member)) + finding.Count;
            }
        }

        // What the change didn't touch is what was there before; the rest was there if there are any left.
        foreach (ScriptFinding finding in byChange[false])
        {
            Take(finding);
        }

        List<ScriptFinding> added = [.. byChange[true].Where(f => !Take(f))];
        return added.Where(f => !f.IsCounted || !TakeCounted(f)).Select(f => Flag(f, file, changed));

        bool Take(ScriptFinding finding)
        {
            if (before.GetValueOrDefault(Same(finding)) is not (> 0 and int left))
            {
                return false;
            }

            before[Same(finding)] = left - 1;
            if (finding.IsCounted)
            {
                counted[(finding.Kind, finding.Member)] -= finding.Count;
            }

            return true;
        }

        bool TakeCounted(ScriptFinding finding)
        {
            int left = counted.GetValueOrDefault((finding.Kind, finding.Member));
            counted[(finding.Kind, finding.Member)] = left - finding.Count;
            return left >= finding.Count;
        }
    }

    private static (FlagKind Kind, string Member, string Key) Same(ScriptFinding finding) => (finding.Kind, finding.Member, finding.Key);

    private static RedFlag Flag(ScriptFinding finding, FlagFile file, ChangedLines changed)
    {
        // The change to it may be on a later line than it starts on, or be only what was removed from it.
        (DiffSide side, int line) = changed.In(finding);
        return new RedFlag(finding.Kind, file.Path, side, line, finding.Message) { Member = finding.Member };
    }
}
