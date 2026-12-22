namespace Lumen.Code.TypeScript.Navigation;

/// <summary>What is written about a value's type: the names of types, and an object type written in place.</summary>
/// <param name="Names">Where in the file each name starts.</param>
/// <param name="Symbol">The symbol that holds the members written in place, or -1.</param>
/// <param name="IsValue">The names are the value itself, not its type: <c>Basket.empty</c> reads a static member, <c>new Basket()</c> has the others.</param>
internal sealed record TsShape(IReadOnlyList<int> Names, int Symbol = -1, bool IsValue = false);
