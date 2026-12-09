namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A name a script declares: a function, class, method, variable, parameter or import binding.</summary>
internal sealed record ScriptDeclaration(int Id, int Start, int Length, string Name, CodeSymbolKind Kind);
