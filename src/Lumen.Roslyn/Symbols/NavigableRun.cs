namespace Lumen.Roslyn.Symbols;

/// <summary>A span that goes somewhere when Ctrl+clicked.</summary>
public sealed record NavigableRun(int Line, int Column, int Length, NavigationTarget Target, SymbolPlace? Place, string Reason, string Assembly, CodeSymbolKind Kind);
