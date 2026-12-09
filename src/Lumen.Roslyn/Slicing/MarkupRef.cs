namespace Lumen.Roslyn.Slicing;

/// <summary>A link written in a page or script, with the 1-based line it is on.</summary>
public sealed record MarkupRef(string Value, int Line);
