namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportSliceFile
{
    /// <summary>The file's pseudonym ("F12").</summary>
    public string File { get; init; } = "";

    /// <summary>An allowlisted framework file name (_Layout, Program…), else empty.</summary>
    public string Name { get; init; } = "";

    /// <summary>The folder: allowlisted segments kept, every other segment a pseudonym ("src/d2/Pages/d7").</summary>
    public string Folder { get; init; } = "";

    public string Extension { get; init; } = "";

    public string Role { get; init; } = "";

    public bool Test { get; init; }

    public string Change { get; init; } = "";

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }

    public int FoldedLines { get; init; }

    /// <summary>Why the file is here, as a kind: an EdgeKind, or Seed, TestSeed, Reached, UsedBySlices, Unreached, Deleted, Mechanical, Other.</summary>
    public string Via { get; init; } = "";

    /// <summary>The section pseudonym ("Page", "H2"); empty when the slice is not split.</summary>
    public string Section { get; init; } = "";

    public int ChangedMembers { get; init; }

    public int OutsideCallers { get; init; }

    /// <summary>Other slices holding the same file.</summary>
    public IReadOnlyList<string> AlsoIn { get; init; } = [];

    public IReadOnlyDictionary<string, object> Extra { get; init; } = new SortedDictionary<string, object>(StringComparer.Ordinal);
}
