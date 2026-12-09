namespace Lumen.Roslyn.Symbols;

/// <summary>A classified run on one line; <see cref="Modifiers"/> are Roslyn's additive classifications ("static symbol").</summary>
public sealed record ClassifiedRun(int Line, int Column, int Length, string Classification, IReadOnlyList<string> Modifiers);
