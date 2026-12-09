namespace Lumen.Roslyn.Symbols;

/// <summary>One result of a usage search. <see cref="Enclosing"/> is the member the usage sits in ("OrderService.Save").</summary>
public sealed record Usage(SymbolPlace Place, UsageKind Kind, string Enclosing, bool InMetadata = false, string Assembly = "");
