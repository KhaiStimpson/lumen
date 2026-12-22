namespace Lumen.Code.TypeScript.Navigation;

/// <summary>What is written about a value's type: the names of types, and an object type written in place.</summary>
/// <param name="Names">Where in the file each name starts.</param>
/// <param name="Symbol">The symbol that holds the members written in place, or -1.</param>
internal sealed record TsShape(IReadOnlyList<int> Names, int Symbol = -1);
