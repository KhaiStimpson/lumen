namespace Lumen.Roslyn.Symbols.Web;

/// <summary>An element's start tag; <see cref="End"/> is after its end tag (or the start tag when it has none).</summary>
internal sealed class RazorElement(string name, int start, int nameStart, int tagEnd, bool selfClosing, IReadOnlyList<RazorAttribute> attributes)
{
    public string Name { get; } = name;

    public int Start { get; } = start;

    public int NameStart { get; } = nameStart;

    public int TagEnd { get; } = tagEnd;

    public bool SelfClosing { get; } = selfClosing;

    public IReadOnlyList<RazorAttribute> Attributes { get; } = attributes;

    public int End { get; set; } = tagEnd;

    /// <summary>The content between the tags of a script or style element (start, length); default otherwise.</summary>
    public (int Start, int Length) RawContent { get; set; } = (-1, 0);

    public RazorAttribute? Attribute(string name) => Attributes.FirstOrDefault(a => a.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
}
