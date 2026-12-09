namespace Lumen.App.Diff;

/// <summary>A changed run inside one line: 0-based column (UTF-16, a tab is one column) and length.</summary>
public readonly record struct LineSpan(int Column, int Length);
