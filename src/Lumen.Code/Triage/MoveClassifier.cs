using Lumen.Analysis;
using Lumen.Domain;
using Microsoft.CodeAnalysis;

namespace Lumen.Roslyn.Triage;

/// <summary>
/// Proves lines are moved code: a member deleted wholesale in one place and added wholesale in another (same file or
/// across files) with an identical token stream. A member moved with edits is paired by name and kind, and only the
/// lines that differ are left as behaviour changes. A hunk mixing moved and other lines is reported in parts.
/// </summary>
public sealed class MoveClassifier : IHunkClassifier
{
    public HunkVerdict? Classify(HunkContext context)
    {
        MoveIndex index = MoveIndex.For(context);
        List<DiffLine> changed = context.Hunk.Lines.Where(l => l.Kind != DiffLineKind.Context).ToList();
        List<MoveLabel?> labels = changed.Select(l => l.Kind == DiffLineKind.Removed
            ? index.BaseLabel(context.File.Path, l.OldNumber)
            : index.HeadLabel(context.File.Path, l.NewNumber)).ToList();
        if (!labels.Any(l => l is { Edited: false }))
        {
            return null;
        }

        // Runs of lines with the same label; blank lines join the run they sit in.
        List<(MoveLabel? Label, List<DiffLine> Lines)> runs = new();
        List<DiffLine> pendingBlank = new();
        for (int i = 0; i < changed.Count; i++)
        {
            if (string.IsNullOrWhiteSpace(changed[i].Text))
            {
                pendingBlank.Add(changed[i]);
                continue;
            }

            if (runs.Count > 0 && Equals(runs[^1].Label, labels[i]))
            {
                runs[^1].Lines.AddRange(pendingBlank);
                runs[^1].Lines.Add(changed[i]);
            }
            else
            {
                runs.Add((labels[i], [.. pendingBlank, changed[i]]));
            }

            pendingBlank.Clear();
        }

        if (runs.Count == 0)
        {
            return null;
        }

        runs[^1].Lines.AddRange(pendingBlank);

        List<HunkPart> parts = runs.Select(r => Part(r.Label, r.Lines, context.File)).ToList();
        return parts.Count == 1
            ? new(parts[0].Class, parts[0].Fold, parts[0].Reasons, parts[0].Group)
            : new(ChangeClass.Move, parts.Min(p => p.Fold), ["moved code"]) { Parts = parts };
    }

    private static HunkPart Part(MoveLabel? label, List<DiffLine> lines, ChangedFile file) => label switch
    {
        { Edited: false } l => new(ChangeClass.Move, l.Pair.Fold, l.Pair.Reasons, new GroupClaim(l.Pair.Key, l.Pair.Title), lines),
        { Edited: true } l => new(ChangeClass.BehaviourChange, FoldKind.Open, [$"edited while moving `{l.Pair.Name}`"], null, lines),
        null when file.Kind == FileChangeKind.Added => new(ChangeClass.NewCode, FoldKind.Open, ["new file"], null, lines),
        null => new(ChangeClass.BehaviourChange, FoldKind.Open, ["changes existing code"], null, lines),
    };
}
