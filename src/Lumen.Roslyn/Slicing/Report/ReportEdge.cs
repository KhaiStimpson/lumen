namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportEdge
{
    public string From { get; init; } = "";

    public string To { get; init; } = "";

    public string Kind { get; init; } = "";

    /// <summary>The kind makes slice membership (not PageLink, Possible or SiteWide).</summary>
    public bool Membership { get; init; }

    /// <summary>The slicer used this link to place the target file.</summary>
    public bool Placed { get; init; }

    /// <summary>How many links of this kind join the two files (members and lines folded together).</summary>
    public int Count { get; init; }
}
