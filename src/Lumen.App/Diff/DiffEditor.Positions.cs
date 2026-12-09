using Avalonia;
using AvaloniaEdit;
using AvaloniaEdit.Rendering;

namespace Lumen.App.Diff;

/// <summary>A place in the editor's text: 1-based document line, 0-based column (UTF-16 offset into the line).</summary>
public readonly record struct DocumentPosition(int Line, int Column);

/// <summary>
/// A place in the file under review: the side (head = <see cref="LineSide.Right"/>,
/// base = <see cref="LineSide.Left"/>), the 1-based line, and the 0-based UTF-16 column of that line. A tab is one column.
/// </summary>
public readonly record struct FilePosition(LineSide Side, int Line, int Column);

/// <summary>
/// Mapping between pointer, caret, document and file positions. The document keeps each code line's text exactly as
/// the file has it (tabs included), so a column in a code row is the file's column.
/// </summary>
public sealed partial class DiffEditor
{
    /// <summary>The character under <paramref name="point"/> (relative to this editor), or null off the text.</summary>
    public DocumentPosition? DocumentPositionAt(Point point)
    {
        TextView view = TextView;
        if (!view.VisualLinesValid || this.TranslatePoint(point, view) is not { } local)
        {
            return null;
        }

        TextViewPosition? position = view.GetPositionFloor(local + view.ScrollOffset);
        return position is { } p ? new DocumentPosition(p.Line, Math.Max(0, p.Column - 1)) : null;
    }

    /// <summary>Where the caret is.</summary>
    public DocumentPosition CaretPosition =>
        new(_editor.TextArea.Caret.Line, Math.Max(0, _editor.TextArea.Caret.Column - 1));

    /// <summary>
    /// The file position a document position shows: removed lines are on the base side, context and added lines on
    /// the head side. Hunk headers, cards and split-view fillers have none.
    /// </summary>
    public FilePosition? ToFilePosition(DocumentPosition position) => ToFilePosition(Diff, position);

    public static FilePosition? ToFilePosition(DiffDocument? diff, DocumentPosition position) => diff?.RowAt(position.Line) switch
    {
        { Kind: DiffRowKind.Removed, OldNumber: > 0 } row => new FilePosition(LineSide.Left, row.OldNumber, position.Column),
        { Kind: DiffRowKind.Added or DiffRowKind.Context, NewNumber: > 0 } row => new FilePosition(LineSide.Right, row.NewNumber, position.Column),
        { Kind: DiffRowKind.Context, OldNumber: > 0 } row => new FilePosition(LineSide.Left, row.OldNumber, position.Column),
        _ => null,
    };

    /// <summary>The document position showing a file position, if this document shows that line.</summary>
    public DocumentPosition? ToDocumentPosition(FilePosition position) =>
        Diff is { } diff && diff.Shows(position.Side, position.Line)
            ? new DocumentPosition(position.Side == LineSide.Left ? diff.DocumentLineForOldLine(position.Line)!.Value : diff.DocumentLineForNewLine(position.Line)!.Value, position.Column)
            : null;
}
