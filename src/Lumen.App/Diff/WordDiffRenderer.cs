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

        IBrush addedFill = owner.Brush("Gauge.DiffAddWord");
        IBrush removedFill = owner.Brush("Gauge.DiffDelWord");
        Pen? addedEdge = null;
        Pen? removedEdge = null;
        foreach (VisualLine visual in textView.VisualLines)
        {
            int number = visual.FirstDocumentLine.LineNumber;
            if (diff.RowAt(number) is not { Kind: DiffRowKind.Added or DiffRowKind.Removed } row || diff.WordChangesAt(number) is not { Count: > 0 } segments)
            {
                continue;
            }

            bool added = row.Kind == DiffRowKind.Added;
            IBrush fill = added ? addedFill : removedFill;
            Pen edge = added
                ? addedEdge ??= new Pen(owner.Brush("Gauge.DiffAddSign"), 1)
                : removedEdge ??= new Pen(owner.Brush("Gauge.DiffDelSign"), 1);
            DocumentLine line = document.GetLineByNumber(number);
            foreach (LineSpan segment in segments)
            {
                int start = line.Offset + Math.Min(segment.Column, line.Length);
                int length = Math.Min(segment.Length, line.EndOffset - start);
                if (length <= 0)
                {
                    continue;
                }

                foreach (Rect rect in BackgroundGeometryBuilder.GetRectsForSegment(textView, new TextSegment { StartOffset = start, Length = length }))
                {
                    drawingContext.DrawRectangle(fill, null, rect, 2, 2);
                    double y = Math.Floor(rect.Bottom) - 0.5;
                    drawingContext.DrawLine(edge, new Point(rect.Left + 1, y), new Point(rect.Right - 1, y));
                }
            }
        }
    }
}
