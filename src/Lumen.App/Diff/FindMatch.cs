namespace Lumen.App.Diff;

/// <summary>A find-in-file hit: document line (1-based), column and length.</summary>
public sealed record FindMatch(int DocumentLine, int Column, int Length);
