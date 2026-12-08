namespace Lumen.App.Diff.Outline;

/// <summary>What a structural range is. Types and members name the sticky header; every multi-line range can fold.</summary>
public enum StructureKind
{
    Namespace,

    /// <summary>A class, struct, interface, record or enum; in a style sheet, a rule; in Razor, an <c>@code</c> block.</summary>
    Type,

    /// <summary>A method, constructor, property, function or arrow function.</summary>
    Member,

    /// <summary>Any other braced block (control flow, object literals, <c>@media</c>).</summary>
    Block,

    /// <summary><c>#region</c> … <c>#endregion</c>.</summary>
    Region,

    /// <summary>A multi-line comment or a run of documentation comment lines.</summary>
    Comment,

    /// <summary>A run of <c>using</c> or <c>import</c> lines.</summary>
    Imports,

    /// <summary>A Razor or HTML element whose body spans lines.</summary>
    Markup,
}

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

/// <summary>
/// Where fold ranges and the outline of a file come from. The app ships <see cref="BraceStructureProvider"/>, which
/// reads braces and indentation. The engine's symbol service (docs/code-area.md, part 2: "file semantics … an
/// outline, fold ranges") will provide a Roslyn-backed implementation over gRPC; plug it in by setting
/// <see cref="DiffEditor.StructureProvider"/>, falling back to the brace provider for files the engine can't read.
/// </summary>
public interface ICodeStructureProvider
{
    /// <param name="path">Repository-relative path; the extension picks the language.</param>
    /// <param name="side">Which side of the change <paramref name="text"/> is (head for the full-file view).</param>
    /// <param name="text">The file's whole text at that side, lines separated by <c>\n</c>.</param>
    ValueTask<CodeStructure> GetStructureAsync(string path, LineSide side, string text, CancellationToken cancellationToken);
}
