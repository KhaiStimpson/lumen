namespace Lumen.Domain;

/// <summary>Every slice for one head, the membership edges, and whether slicing fell back to the file list.</summary>
public sealed record SliceResult(IReadOnlyList<Slice> Slices, IReadOnlyList<SliceEdge> Edges)
{
    public bool FellBack { get; init; }

    public string? FallbackReason { get; init; }

    public TimeSpan Duration { get; init; }

    public static SliceResult Fallback(string reason, TimeSpan duration) => new([], []) { FellBack = true, FallbackReason = reason, Duration = duration };
}
