namespace Lumen.Roslyn.Symbols.Web;

/// <summary>An attribute of a start tag; <see cref="ValueStart"/> is inside the quotes, -1 when it has no value.</summary>
internal sealed record RazorAttribute(string Name, int NameStart, int ValueStart, int ValueLength)
{
    public bool HasValue => ValueStart >= 0;
}
