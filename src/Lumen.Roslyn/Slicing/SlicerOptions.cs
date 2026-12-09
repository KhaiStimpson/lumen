namespace Lumen.Roslyn.Slicing;

/// <summary>Knobs for the slicer, tuned on the fixture and on real changes.</summary>
public sealed record SlicerOptions
{
    /// <summary>How many links growth follows from a seed.</summary>
    public int DepthCap { get; init; } = 6;

    /// <summary>Above this many files or open lines, a page or controller slice is split into sub-sections by handler or action.</summary>
    public int SectionFiles { get; init; } = 10;

    public int SectionLines { get; init; } = 400;

    /// <summary>
    /// A page whose slice holds only its own files, with at most this many lines to read, joins the other such pages of
    /// its folder in one slice ("Contacts · 6 pages") instead of standing alone.
    /// </summary>
    public int ThinPageLines { get; init; } = 150;
}
