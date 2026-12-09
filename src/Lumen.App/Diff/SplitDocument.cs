namespace Lumen.App.Diff;

/// <summary>A diff laid out side by side; the maps take a unified document line to each side's line.</summary>
public sealed record SplitDocument(DiffDocument Left, DiffDocument Right, IReadOnlyList<int> LeftLines, IReadOnlyList<int> RightLines);
