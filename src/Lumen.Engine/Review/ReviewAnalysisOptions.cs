using Lumen.Roslyn.Slicing;

namespace Lumen.Engine.Review;

/// <summary>Limits for the review analysis. The slicing budget is measured on the fixture.</summary>
public sealed record ReviewAnalysisOptions
{
    /// <summary>
    /// A safety net, not a target: past this, slicing stops and the review stays on the file list with the mechanical
    /// folds. Slicing runs after the diff, folds and red flags are published, so a long one never blocks reading.
    /// </summary>
    public TimeSpan SliceBudget { get; init; } = TimeSpan.FromMinutes(10);

    /// <summary>A file with more changed lines than this, and at least two changed members, is marked per member.</summary>
    public int MemberUnitLines { get; init; } = 150;

    public SlicerOptions Slicer { get; init; } = new();
}
