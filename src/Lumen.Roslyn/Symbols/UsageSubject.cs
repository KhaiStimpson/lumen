using Microsoft.CodeAnalysis;

namespace Lumen.Roslyn.Symbols;

/// <summary>
/// What a usage search is about: a C# symbol (whose markup usages come with it), or a markup target such as a partial
/// view, an element id, a class, a script name. <see cref="Keys"/> find the markup links that reach it.
/// </summary>
public sealed record UsageSubject(string Signature, CodeSymbolKind Kind, ISymbol? Symbol, IReadOnlyList<string> Keys);
