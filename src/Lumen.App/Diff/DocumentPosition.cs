namespace Lumen.App.Diff;

/// <summary>A place in the editor's text: 1-based document line, 0-based column (UTF-16 offset into the line).</summary>
public readonly record struct DocumentPosition(int Line, int Column);
