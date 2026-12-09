namespace Lumen.Domain;

/// <summary>A changed file in a slice: its place in the reading order, why it is there, and its slice members.</summary>
public sealed record SliceFile(string Path, int Order, string Why)
{
    /// <summary>Changed members ("Type.Member") that belong to this slice; empty when the whole file does.</summary>
    public IReadOnlyList<string> Members { get; init; } = [];

    /// <summary>The handler sub-section ("OnGet", "OnPostSave") in a split slice; empty otherwise.</summary>
    public string Section { get; init; } = "";

    /// <summary>For Unlinked: how many unchanged files use this one.</summary>
    public int OutsideCallers { get; init; }
}
