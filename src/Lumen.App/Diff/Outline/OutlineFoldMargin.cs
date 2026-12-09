using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace Lumen.App.Diff.Outline;

/// <summary>Chevrons beside each foldable header line: down when open, right when folded.</summary>
internal sealed class OutlineFoldMargin : AbstractMargin
{
    private const double MarginWidth = 14;
    private readonly OutlineFolding _folding;
    private readonly DiffEditor _owner;
    private int? _hoverLine;

    public OutlineFoldMargin(OutlineFolding folding, DiffEditor owner)
    {
        _folding = folding;
        _owner = owner;
        Cursor = new Cursor(StandardCursorType.Hand);
        Name = "OutlineFoldMargin";
    }

    protected override Size MeasureOverride(Size availableSize) => new(MarginWidth, 0);

    protected override void OnTextViewChanged(TextView? oldTextView, TextView? newTextView)
    {
        if (oldTextView is not null)
        {
            oldTextView.VisualLinesChanged -= OnVisualLinesChanged;
        }

        if (newTextView is not null)
        {
            newTextView.VisualLinesChanged += OnVisualLinesChanged;
        }

        base.OnTextViewChanged(oldTextView, newTextView);
    }

    private void OnVisualLinesChanged(object? sender, EventArgs e) => InvalidateVisual();

    public override void Render(DrawingContext context)
    {
        if (TextView is not { VisualLinesValid: true } view || !_folding.IsActive)
        {
            return;
        }

        context.FillRectangle(_owner.Brush("Surface.Pane"), new Rect(Bounds.Size));
        Pen quiet = new(_owner.Brush("Text.Secondary"), 1.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        Pen strong = new(_owner.Brush("Text.Primary"), 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (VisualLine line in view.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            if (_folding.StartingOn(number).FirstOrDefault() is not { } section)
            {
                continue;
            }

            double height = Math.Min(line.Height, view.DefaultLineHeight);
            Point centre = new(MarginWidth / 2, line.VisualTop - view.VerticalOffset + (height / 2));
            Pen pen = number == _hoverLine || section.IsFolded ? strong : quiet;
            double s = 3.0;
            if (section.IsFolded)
            {
                context.DrawLine(pen, new Point(centre.X - (s / 2), centre.Y - s), new Point(centre.X + (s / 2), centre.Y));
                context.DrawLine(pen, new Point(centre.X + (s / 2), centre.Y), new Point(centre.X - (s / 2), centre.Y + s));
            }
            else
            {
                context.DrawLine(pen, new Point(centre.X - s, centre.Y - (s / 2)), new Point(centre.X, centre.Y + (s / 2)));
                context.DrawLine(pen, new Point(centre.X, centre.Y + (s / 2)), new Point(centre.X + s, centre.Y - (s / 2)));
            }
        }
    }

    private int? LineAt(Point position) =>
        TextView is { VisualLinesValid: true } view ? view.GetVisualLineFromVisualTop(position.Y + view.VerticalOffset)?.FirstDocumentLine.LineNumber : null;

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        int? line = LineAt(e.GetPosition(this));
        if (line != _hoverLine)
        {
            _hoverLine = line;
            ToolTip.SetTip(this, line is { } l && _folding.StartingOn(l).FirstOrDefault() is { } section
                ? section.IsFolded ? "Expand (Ctrl+M, M)" : "Collapse (Ctrl+M, M)"
                : null);
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        _hoverLine = null;
        InvalidateVisual();
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (LineAt(e.GetPosition(this)) is { } line && _folding.StartingOn(line).FirstOrDefault() is { } section)
        {
            _folding.Toggle(section);
            e.Handled = true;
        }
    }
}
