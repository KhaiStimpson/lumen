namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A place in a file: a view, a script, an element's id, a stylesheet rule, a script declaration.</summary>
internal sealed record PlaceTarget(string Key, string Path, int Line, int Column, int Length, string Name, CodeSymbolKind Kind) : WebTarget(Key);
