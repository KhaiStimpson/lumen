using System.Globalization;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.ViewModels;

public static class DiffFolds
{
    public static string IdFor(HunkTriage hunk) =>
        string.Create(CultureInfo.InvariantCulture, $"{hunk.Path}#{hunk.OldStart}:{hunk.NewStart}");

    /// <summary>
    /// Folds only what the engine marked as folded: proven mechanical, or a listed boilerplate shape. Proven-but-worth-
    /// seeing hunks (ripple call sites, moves into another type) carry <see cref="FoldKind.Open"/> and stay open.
    /// </summary>
    public static bool Folds(HunkTriage hunk) => hunk.Fold is FoldKind.Mechanical or FoldKind.Boilerplate;

    public static IReadOnlyList<DiffFold> For(TriageReady? triage, string path, IReadOnlySet<string> expanded) =>
        triage is null
            ? []
            : [.. triage.Hunks.Where(h => h.Path == path && Folds(h)).Select(h => new DiffFold(IdFor(h), h.OldStart, h.OldEnd, h.NewStart, h.NewEnd, expanded.Contains(IdFor(h))))];
}
