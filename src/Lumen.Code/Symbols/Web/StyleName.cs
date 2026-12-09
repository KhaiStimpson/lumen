namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A Sass or Less variable, mixin or function, defined (<c>$gap: 4px;</c>, <c>@mixin card</c>) or used.</summary>
internal sealed record StyleName(int Start, int Length, string Name, StyleNameKind Kind, bool IsDefinition);
