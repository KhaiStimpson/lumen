namespace Lumen.Roslyn.Symbols;

public sealed record FileSemantics(
    string Path,
    string Project,
    IReadOnlyList<ClassifiedRun> Classifications,
    IReadOnlyList<NavigableRun> Navigable,
    IReadOnlyList<OutlineEntry> Outline,
    IReadOnlyList<FoldRun> Folds);
