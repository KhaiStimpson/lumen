namespace Lumen.Roslyn.Symbols.Web;

/// <summary>Something a web file declares that usages can be searched for: an element id, a rule's class, a script name.</summary>
internal sealed record WebDeclaration(int Line, int Column, int Length, string Key, string Name, CodeSymbolKind Kind, string Detail);
