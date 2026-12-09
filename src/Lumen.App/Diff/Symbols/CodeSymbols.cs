using Lumen.Contracts;

namespace Lumen.App.Diff.Symbols;

/// <summary>
/// The engine's answers for one file (<see cref="FileSymbols"/>), per side, indexed by
/// line for the editor: classifications for semantic colours and navigable spans for Ctrl+click. A diff document shows
/// removed lines from the base side and everything else from the head, so each row reads its own side's answer. A side
/// without a READY answer has nothing here, and the editor keeps TextMate for its rows.
/// </summary>
public sealed class CodeSymbols
{
    public static readonly CodeSymbols None = new("", null, null);

    private readonly Side _head;
    private readonly Side _base;

    public CodeSymbols(string path, FileSymbols? head, FileSymbols? @base)
    {
        Path = path;
        Head = head;
        Base = @base;
        _head = new Side(head);
        _base = new Side(@base);
    }

    public string Path { get; }

    /// <summary>The head side's answer as it came (any status), or null before it arrived.</summary>
    public FileSymbols? Head { get; }

    public FileSymbols? Base { get; }

    public FileSymbols? For(LineSide side) => side == LineSide.Left ? Base : Head;

    /// <summary>This side has classifications to colour with.</summary>
    public bool IsReady(LineSide side) => (side == LineSide.Left ? _base : _head).Ready;

    public bool IsEmpty => !_head.Ready && !_base.Ready;

    /// <summary>The classified runs of <paramref name="line"/> (1-based, file line) on that side, in column order.</summary>
    public IReadOnlyList<ClassifiedSpan> ClassificationsOn(LineSide side, int line) =>
        (side == LineSide.Left ? _base : _head).Classified.TryGetValue(line, out IReadOnlyList<ClassifiedSpan>? spans) ? spans : [];

    public IReadOnlyList<NavigableSpan> NavigableOn(LineSide side, int line) =>
        (side == LineSide.Left ? _base : _head).Navigable.TryGetValue(line, out IReadOnlyList<NavigableSpan>? spans) ? spans : [];

    /// <summary>
    /// The navigable name at a file position. <paramref name="inclusiveEnd"/> also takes the column just after the name
    /// (a caret at the end of a word, as F12 does in Visual Studio); the pointer takes the character under it.
    /// </summary>
    public NavigableSpan? NavigableAt(FilePosition position, bool inclusiveEnd = false)
    {
        foreach (NavigableSpan span in NavigableOn(position.Side, position.Line))
        {
            int end = span.Column + span.Length;
            if (position.Column >= span.Column && (position.Column < end || (inclusiveEnd && position.Column == end)))
            {
                return span;
            }
        }

        return null;
    }

    /// <summary>The token (classified run) at a file position: what the hover rests on.</summary>
    public ClassifiedSpan? TokenAt(FilePosition position)
    {
        foreach (ClassifiedSpan span in ClassificationsOn(position.Side, position.Line))
        {
            if (position.Column >= span.Column && position.Column < span.Column + span.Length)
            {
                return span;
            }
        }

        return null;
    }

    private sealed class Side
    {
        public Side(FileSymbols? symbols)
        {
            Ready = symbols?.Status == SymbolStatus.Ready;
            if (!Ready)
            {
                return;
            }

            Classified = symbols!.Classifications
                .GroupBy(s => s.Line)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<ClassifiedSpan>)[.. g.OrderBy(s => s.Column)]);
            Navigable = symbols.Navigable
                .GroupBy(s => s.Line)
                .ToDictionary(g => g.Key, g => (IReadOnlyList<NavigableSpan>)[.. g.OrderBy(s => s.Column)]);
        }

        public bool Ready { get; }

        public Dictionary<int, IReadOnlyList<ClassifiedSpan>> Classified { get; } = [];

        public Dictionary<int, IReadOnlyList<NavigableSpan>> Navigable { get; } = [];
    }
}
