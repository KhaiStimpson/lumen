namespace Lumen.Roslyn.Symbols;

/// <summary>Lines that fold together; <see cref="Label"/> is what a folded range shows.</summary>
public sealed record FoldRun(int StartLine, int EndLine, CodeFoldKind Kind, string Label);
