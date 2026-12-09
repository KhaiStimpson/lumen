namespace Lumen.Roslyn.Symbols;

/// <summary>A type or member in a file's outline; <see cref="Depth"/> is its nesting (0 for a top-level type).</summary>
public sealed record OutlineEntry(string Name, CodeSymbolKind Kind, int Line, int Column, int Length, int EndLine, int Depth, string Detail, bool Changed);
