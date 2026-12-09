namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A C# type or member, found through Roslyn when asked (so building links binds nothing).</summary>
internal sealed record CSharpTarget(string Key, string Path, string QualifiedType, string? Member) : WebTarget(Key);
