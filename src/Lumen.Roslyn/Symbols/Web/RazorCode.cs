namespace Lumen.Roslyn.Symbols.Web;

internal sealed record RazorCode(RazorCodeKind Kind, RazorCodePlace Place, int Start, int Length, string Literal = "");
