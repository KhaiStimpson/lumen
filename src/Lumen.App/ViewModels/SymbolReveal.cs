using Lumen.App.Diff;

namespace Lumen.App.ViewModels;

/// <summary>Reveal and select a name in the shown file (side, 1-based line, 0-based column and length).</summary>
public sealed record SymbolReveal(LineSide Side, int Line, int Column, int Length);
