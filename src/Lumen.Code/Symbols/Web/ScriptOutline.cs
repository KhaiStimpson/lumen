namespace Lumen.Roslyn.Symbols.Web;

/// <summary>An outline entry by offsets; <see cref="End"/> is the end of the whole declaration.</summary>
internal sealed record ScriptOutline(string Name, CodeSymbolKind Kind, int Start, int Length, int End, int Depth, string Detail);
