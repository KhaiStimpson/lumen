namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A module specifier (<c>'./x.js'</c>) and the local bindings it brings in (imported name → declaration id).</summary>
internal sealed record ScriptImport(int Start, int Length, string Spec, IReadOnlyList<(string Imported, int Declaration)> Bindings);
