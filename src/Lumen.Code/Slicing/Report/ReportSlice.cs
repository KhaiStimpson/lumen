namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportSlice
{
    /// <summary>The slice's pseudonym ("S3").</summary>
    public string Slice { get; init; } = "";

    public string Kind { get; init; } = "";

    public string Seed { get; init; } = "";

    public int FileCount { get; init; }

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }

    public IReadOnlyList<ReportSection> Sections { get; init; } = [];

    public int PossibleLinks { get; init; }

    public IReadOnlyDictionary<string, int> PossibleByReason { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public int PageLinks { get; init; }

    /// <summary>
    /// What the slice is beyond its kind: which supporting group (SiteWide, Styles, OtherTests, BuildAndConfig,
    /// Infrastructure, Docs, OtherFiles), or PagesTogether for pages read together by folder. Empty otherwise.
    /// </summary>
    public string Group { get; init; } = "";

    /// <summary>
    /// The line under the slice's title, as a class: UsedBySlices, UsedByShared, ReachedFromUnchanged, UsedByUnchanged,
    /// NothingUses, or None.
    /// </summary>
    public string Caption { get; init; } = "";

    /// <summary>The shared groups this slice uses (their stand-ins): its files there are read once, in that group.</summary>
    public IReadOnlyList<string> Uses { get; init; } = [];

    /// <summary>For a shared group: how many slices use it.</summary>
    public int UsedBy { get; init; }

    public IReadOnlyList<ReportSliceFile> Files { get; init; } = [];

    /// <summary>Slice fields this report version does not know, made safe (numbers, kinds, pseudonyms).</summary>
    public IReadOnlyDictionary<string, object> Extra { get; init; } = new SortedDictionary<string, object>(StringComparer.Ordinal);
}
