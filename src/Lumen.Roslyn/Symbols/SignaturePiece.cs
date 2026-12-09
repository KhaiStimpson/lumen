namespace Lumen.Roslyn.Symbols;

/// <summary>A run of a hover signature and its Roslyn classification name ("class name", "keyword"; empty for spaces).</summary>
public sealed record SignaturePiece(string Text, string Classification);
