namespace Lumen.Roslyn.Symbols.Web;

/// <summary>An <c>@use</c>, <c>@forward</c> or <c>@import</c> target (the text inside the quotes).</summary>
internal sealed record StyleImportRef(int Start, int Length, string Spec);
