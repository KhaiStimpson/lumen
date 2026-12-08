using Avalonia;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;

namespace Lumen.App.Diff;

/// <summary>
/// The changed words of a replaced line (<see cref="DiffDocument.WordChangesAt"/>): a stronger background than the
/// line's, with a thin underline in the line's sign colour so the mark doesn't rest on colour alone.
/// </summary>
internal sealed class WordDiffRenderer(DiffEditor owner) : IBackgroundRenderer
{
    public KnownLayer Layer => KnownLayer.Background;

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (owner.Diff is not { } diff || textView.Document is not { } document || !textView.VisualLinesValid)
        {
            return;
        }

        var addedFill = owner.Brush("Diff.Added.Word");
        var removedFill = owner.Brush("Diff.Removed.Word");
        Pen? addedEdge = null;
        Pen? removedEdge = null;
        foreach (var visual in textView.VisualLines)
        {
            var number = visual.FirstDocumentLine.LineNumber;
            if (diff.RowAt(number) is not { Kind: DiffRowKind.Added or DiffRowKind.Removed } row || diff.WordChangesAt(number) is not { Count: > 0 } segments)
            {
                continue;
            }

            var added = row.Kind == DiffRowKind.Added;
            var fill = added ? addedFill : removedFill;
            var edge = added
                ? addedEdge ??= new Pen(owner.Brush("Diff.Added.Sign"), 1)
                : removedEdge ??= new Pen(owner.Brush("Diff.Removed.Sign"), 1);
            var line = document.GetLineByNumber(number);
            foreach (var segment in segments)
            {
                var start = line.Offset + Math.Min(segment.Column, line.Length);
                var length = Math.Min(segment.Length, line.EndOffset - start);
                if (length <= 0)
                {
                    continue;
                }

                foreach (var rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, Length = length }))
                {
                    drawingContext.DrawRectangle(fill, null, rect, 2, 2);
                    var y = Math.Floor(rect.Bottom) - 0.5;
                    drawingContext.DrawLine(edge, new Point(rect.Left + 1, y), new Point(rect.Right - 1, y));
                }
            }
        }
    }
}
