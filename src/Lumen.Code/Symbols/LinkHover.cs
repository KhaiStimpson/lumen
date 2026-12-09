namespace Lumen.Roslyn.Symbols;

/// <summary>A hover on a markup link: why it goes where it goes and the first lines there.</summary>
public sealed record LinkHover(string Reason, string Preview);
