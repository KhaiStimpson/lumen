namespace Lumen.Roslyn.Symbols.Web;

/// <summary>An exported name and the declaration behind it (-1 for an anonymous default export).</summary>
internal sealed record ScriptExport(string Name, int Declaration, int Start, int Length);
