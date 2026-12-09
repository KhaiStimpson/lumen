namespace Lumen.App.Diff.Outline;

/// <summary>
/// A structural range of a file: 1-based lines of the file's own text (<see cref="EndLine"/> inclusive), what it is
/// and a short name to show ("class OrderService", "PlaceOrder()", ".card").
/// </summary>
public sealed record StructureRange(int StartLine, int EndLine, StructureKind Kind, string Name)
{
    public bool Contains(int line) => line >= StartLine && line <= EndLine;

    /// <summary>Lines hidden when the range is folded: everything after its first line.</summary>
    public int HiddenLines => EndLine - StartLine;
}
