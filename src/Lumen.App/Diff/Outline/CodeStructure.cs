namespace Lumen.App.Diff.Outline;

/// <summary>The fold ranges and scopes of one file, outermost first.</summary>
public sealed class CodeStructure
{
    public static readonly CodeStructure Empty = new([]);

    public CodeStructure(IEnumerable<StructureRange> ranges)
    {
        Ranges = [.. ranges.OrderBy(r => r.StartLine).ThenByDescending(r => r.EndLine)];
    }

    /// <summary>Every range, ordered by start line, outer ranges before the ranges they contain.</summary>
    public IReadOnlyList<StructureRange> Ranges { get; }

    /// <summary>Ranges that can fold: anything spanning more than one line.</summary>
    public IEnumerable<StructureRange> FoldRanges => Ranges.Where(r => r.EndLine > r.StartLine);

    /// <summary>The types and members enclosing <paramref name="line"/>, outermost first (the sticky header's path).</summary>
    public IReadOnlyList<StructureRange> EnclosingScopes(int line) =>
        [.. Ranges.Where(r => r.Kind is StructureKind.Type or StructureKind.Member && r.Contains(line))];
}
