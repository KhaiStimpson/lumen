namespace Lumen.Roslyn.Slicing;

/// <summary>A type as written in source: its simple name, any qualifier, and the type arguments' names.</summary>
public sealed record TypeRef(string Name, string? Qualifier, IReadOnlyList<TypeRef> Arguments)
{
    public override string ToString() => Arguments.Count == 0 ? Name : $"{Name}<{string.Join(", ", Arguments)}>";
}
