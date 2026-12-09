namespace Lumen.Roslyn.Symbols.Web;

/// <summary>A <c>.class</c> or <c>#id</c> in a rule's selector.</summary>
internal sealed record StyleSelector(int Start, int Length, string Name, bool IsClass);
