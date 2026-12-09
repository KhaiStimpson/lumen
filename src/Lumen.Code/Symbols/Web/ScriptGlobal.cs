namespace Lumen.Roslyn.Symbols.Web;

/// <summary>
/// One segment of a dotted global (<c>OrderLines</c> in <c>Shop.OrderLines.render</c>) with the name up to it, used or
/// defined; jQuery plugins are "$.fn.name". Resolved across scripts by the slicer's rules.
/// </summary>
internal sealed record ScriptGlobal(int Start, int Length, string Name, bool IsDefinition);
