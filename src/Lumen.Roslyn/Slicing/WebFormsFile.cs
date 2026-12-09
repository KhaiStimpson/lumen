namespace Lumen.Roslyn.Slicing;

/// <summary>A WebForms page, control or master page and what it registers and loads.</summary>
public sealed record WebFormsFile(string Path)
{
    public string? CodeBehind { get; init; }

    public string? Inherits { get; init; }

    public IReadOnlyList<MarkupRef> Registers { get; init; } = [];

    public IReadOnlyList<MarkupRef> Scripts { get; init; } = [];

    public string? MasterPage { get; init; }

    /// <summary>The line of the directive naming <see cref="MasterPage"/>, or 0.</summary>
    public int MasterPageLine { get; init; }
}
