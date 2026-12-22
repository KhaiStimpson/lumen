namespace Lumen.Domain;

/// <summary>Every slice for one head, the membership edges, and whether slicing fell back to the file list.</summary>
public sealed record SliceResult(IReadOnlyList<Slice> Slices, IReadOnlyList<SliceEdge> Edges)
{
    public bool FellBack { get; init; }

    public string? FallbackReason { get; init; }

    /// <summary>What the slices are missing, in a sentence: files that could not be read for links. Null when nothing is.</summary>
    public string? Notice { get; init; }

    public TimeSpan Duration { get; init; }

    public static SliceResult Fallback(string reason, TimeSpan duration) => new([], []) { FellBack = true, FallbackReason = reason, Duration = duration };
}
