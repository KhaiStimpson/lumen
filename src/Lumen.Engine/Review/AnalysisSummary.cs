namespace Lumen.Engine.Review;

/// <summary>What the last analysis of a target left behind, written after each analysis and read by the inbox.</summary>
public sealed record AnalysisSummary(string Head, int ChangedLines, int OpenLines, IReadOnlyList<IReadOnlyList<string>> SliceUnits, IReadOnlyDictionary<string, string> Fingerprints)
{
    /// <summary>Changed lines folded as proven mechanical. Absent in summaries written before the inbox workbench.</summary>
    public int MechanicalLines { get; init; }

    /// <summary>Changed lines summarised as boilerplate.</summary>
    public int BoilerplateLines { get; init; }

    /// <summary>The slices in reading order, mechanical-only left out.</summary>
    public IReadOnlyList<SummarySlice> Slices { get; init; } = [];

    public IReadOnlyList<SummaryFlag> Flags { get; init; } = [];

    /// <summary>Every changed path, for the inbox's touches: filter.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];
}
