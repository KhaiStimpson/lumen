namespace Lumen.Roslyn.Symbols;

/// <summary>A changed member's reference counts: in total, and in files outside the change.</summary>
public sealed record MemberLens(string Name, CodeSymbolKind Kind, int Line, int Column, int Length, string Display, int References, int OutsideChange);
