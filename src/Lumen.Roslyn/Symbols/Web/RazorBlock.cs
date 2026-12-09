namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A region worth folding or listing: a section, a code block, a control-flow block, <c>@functions</c>.</summary>
internal sealed record RazorBlock(string Kind, string Label, int Start, int End, int LabelStart, int LabelLength);
