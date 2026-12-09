namespace Lumen.Roslyn.Symbols;

/// <summary>Where a symbol is declared; metadata symbols have an empty path and name their assembly.</summary>
public sealed record DefinitionResult(SymbolPlace Place, bool InMetadata, string Assembly);
