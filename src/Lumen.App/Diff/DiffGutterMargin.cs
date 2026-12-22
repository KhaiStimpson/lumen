using System.Globalization;
using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Lumen.App.Motion;

namespace Lumen.App.Diff;

/// <summary>Old/new line numbers, +/- signs and review markers.</summary>
internal sealed class DiffGutterMargin : AbstractMargin
{
    private const double MarkerWidth = 18;
    /// <summary>A new marker arrives with the reveal role: a fast fade, growing from 0.96.</summary>
    private static readonly TimeSpan ArrivalDuration = GaugeMotion.Fast;
    private readonly DiffEditor _owner;
    private readonly Dictionary<string, DateTime> _arrivals = new(StringComparer.Ordinal);

    public DiffGutterMargin(DiffEditor owner)
    {
        _owner = owner;
        Cursor = new Cursor(StandardCursorType.Arrow);
    }

    public event Action<string>? MarkerClicked;

    public event Action<LineCommentRequest>? CommentRequested;

    private int? _hoverLine;
    private (LineSide Side, int Line, int DocumentLine)? _pressed;
    private (string? Path, LineSide Side, int Line)? _lastTarget;

    private double DigitWidth => Measure("0").Width;

    private int Digits
    {
        get
        {
            int max = _owner.Diff?.Rows.Select(r => Math.Max(r.OldNumber, r.NewNumber)).DefaultIfEmpty(0).Max() ?? 0;
            return Math.Max(3, max.ToString(CultureInfo.InvariantCulture).Length);
        }
    }

    private double ColumnWidth => (Digits * DigitWidth) + 14;

    private int Columns => _owner.NumberSide is null ? 2 : 1;

    protected override Size MeasureOverride(Size availableSize) =>
        new(MarkerWidth + (ColumnWidth * Columns) + 18, 0);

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
        TextView view = TextView;
        if (view is null || !view.VisualLinesValid || _owner.Diff is null)
        {
            return;
        }

        context.FillRectangle(_owner.Brush("Gauge.Bg0"), new Rect(Bounds.Size));
        IBrush numberBrush = _owner.Brush("Gauge.Fg3");
        IBrush addedSign = _owner.Brush("Gauge.DiffAddSign");
        IBrush removedSign = _owner.Brush("Gauge.DiffDelSign");
        IBrush addedGutter = _owner.Brush("Gauge.DiffAddGutter");
        IBrush removedGutter = _owner.Brush("Gauge.DiffDelGutter");
        IBrush hunk = _owner.Brush("Gauge.DiffHunk");
        ILookup<int, GutterMarker> markers = _owner.Markers.ToLookup(m => m.NewLine);
        bool allAdded = _owner.Diff.IsAllAdded;

        foreach (VisualLine line in view.VisualLines)
        {
            DiffRow? row = _owner.RowAt(line.FirstDocumentLine.LineNumber);
            if (row is null)
            {
                continue;
            }

            double y = line.VisualTop - view.VerticalOffset;
            Rect rowRect = new(MarkerWidth, y, Bounds.Width - MarkerWidth, line.Height);
            switch (row.Kind)
            {
                case DiffRowKind.Added when !allAdded:
                    context.FillRectangle(addedGutter, rowRect);
                    break;
                case DiffRowKind.Removed:
                    context.FillRectangle(removedGutter, rowRect);
                    break;
                case DiffRowKind.HunkHeader:
                    context.FillRectangle(hunk, rowRect);
                    break;
            }

            if (row.Kind == DiffRowKind.Card)
            {
                continue;
            }

            double textHeight = Measure("0").Height;
            double textY = y + ((Math.Min(line.Height, view.DefaultLineHeight) - textHeight) / 2);
            LineSide? side = _owner.NumberSide;
            if (row.OldNumber > 0 && side != LineSide.Right)
            {
                DrawRight(context, row.OldNumber.ToString(CultureInfo.InvariantCulture), MarkerWidth + ColumnWidth - 6, textY, numberBrush);
            }

            if (row.NewNumber > 0 && side != LineSide.Left)
            {
                DrawRight(context, row.NewNumber.ToString(CultureInfo.InvariantCulture), MarkerWidth + (ColumnWidth * Columns) - 6, textY, numberBrush);
            }

            if ((row.Kind == DiffRowKind.Added && !allAdded) || row.Kind == DiffRowKind.Removed)
            {
                FormattedText sign = Text(row.Kind == DiffRowKind.Added ? "+" : "−", row.Kind == DiffRowKind.Added ? addedSign : removedSign);
                context.DrawText(sign, new Point(MarkerWidth + (ColumnWidth * Columns) + 4, textY));
            }

            double centerY = y + (Math.Min(line.Height, view.DefaultLineHeight) / 2);
            bool hasMarker = false;
            if (row.NewNumber > 0)
            {
                foreach (GutterMarker marker in markers[row.NewNumber])
                {
                    DrawMarker(context, marker, centerY);
                    hasMarker = true;
                }
            }

            // "+" on the hovered line: click to comment, drag or shift-click for a range.
            if (!hasMarker && _owner.AllowComments && _hoverLine == line.FirstDocumentLine.LineNumber && DiffDocument.CommentTarget(row) is not null)
            {
                DrawPlus(context, centerY);
            }
        }

        // Evidence arrival: a new marker is revealed once — no toasts.
        if (_arrivals.Values.Any(t => App.Time.GetUtcNow().UtcDateTime - t < ArrivalDuration))
        {
            Avalonia.Threading.DispatcherTimer.RunOnce(InvalidateVisual, Services.Timings.FrameInterval);
        }
    }

    private void DrawPlus(DrawingContext context, double centerY)
    {
        double size = 14.0;
        Rect rect = new((MarkerWidth - size) / 2, centerY - (size / 2), size, size);
        context.DrawRectangle(_owner.Brush("Gauge.Accent"), null, rect, 3, 3);
        Pen pen = new(_owner.Brush("Gauge.AccentInk"), 1.6, lineCap: PenLineCap.Round);
        context.DrawLine(pen, new Point(rect.Center.X, rect.Top + 3.5), new Point(rect.Center.X, rect.Bottom - 3.5));
        context.DrawLine(pen, new Point(rect.Left + 3.5, rect.Center.Y), new Point(rect.Right - 3.5, rect.Center.Y));
    }

    private void DrawMarker(DrawingContext context, GutterMarker marker, double centerY)
    {
        if (marker.Kind == "Risk")
        {
            DrawRisk(context, marker, centerY);
            return;
        }

        IBrush brush = _owner.Brush(MarkerBrushKey(marker));
        double size = marker.IsCurrent ? 11.0 : 9.0;
        Point center = new(MarkerWidth / 2, centerY);

        if (marker.IsNew && !App.Motion.ReducedMotion)
        {
            _arrivals.TryAdd(marker.Id, App.Time.GetUtcNow().UtcDateTime);
        }

        double arrival = 1;
        if (_arrivals.TryGetValue(marker.Id, out DateTime arrived) && App.Time.GetUtcNow().UtcDateTime - arrived is var age && age < ArrivalDuration)
        {
            arrival = GaugeMotion.EaseEnter.Ease(age / ArrivalDuration);
            size *= 0.96 + (0.04 * arrival);
        }

        using DrawingContext.PushedState revealed = context.PushOpacity(arrival);
        Geometry geometry = MarkerGeometry(marker, center, size);
        if (marker.IsResolved)
        {
            context.DrawGeometry(null, new Pen(brush, 1.8, lineCap: PenLineCap.Round), geometry);
        }
        else
        {
            context.DrawGeometry(brush, marker.IsCurrent ? new Pen(_owner.Brush("Gauge.Bg0"), 1.5) : null, geometry);
        }
    }

    /// <summary>A walkthrough risky area: a hollow diamond, ticked once checked off. Never a review finding's shape.</summary>
    private void DrawRisk(DrawingContext context, GutterMarker marker, double centerY) =>
        DrawMarkerShape(context, _owner, marker, new Point(MarkerWidth / 2, centerY), marker.IsCurrent ? 12.0 : 10.0);

    /// <summary>A marker's shape without the arrival animation (the overview ruler draws these small).</summary>
    internal static void DrawMarkerShape(DrawingContext context, DiffEditor owner, GutterMarker marker, Point center, double size)
    {
        IBrush brush = owner.Brush(MarkerBrushKey(marker));
        Geometry geometry = MarkerGeometry(marker, center, size);
        if (marker.IsResolved || marker.Kind == "Risk")
        {
            context.DrawGeometry(null, new Pen(brush, marker.IsCurrent && marker.Kind == "Risk" ? 2.2 : 1.6, lineCap: PenLineCap.Round), geometry);
        }
        else
        {
            context.DrawGeometry(brush, null, geometry);
        }
    }

    private static string MarkerBrushKey(GutterMarker marker) => marker.IsResolved ? "Gauge.Ok" : marker.Kind switch
    {
        "Risk" => "Gauge.Warn",
        "CorrectnessRisk" or "SecurityRisk" => "Gauge.Crit",
        "BehaviourChange" => "Gauge.Accent",
        "ArchitectureDrift" => "Gauge.Code",
        _ => "Gauge.Warn",
    };

    private static Geometry MarkerGeometry(GutterMarker marker, Point center, double size) => marker.IsResolved ? Check(center, size) : marker.Kind switch
    {
        "CorrectnessRisk" or "SecurityRisk" => Octagon(center, size),
        "BehaviourChange" => new EllipseGeometry(new Rect(center.X - (size / 2), center.Y - (size / 2), size, size)),
        "ArchitectureDrift" or "Risk" => Diamond(center, size),
        _ => Triangle(center, size),
    };

    private (int DocumentLine, DiffRow Row)? RowUnder(Point position)
    {
        TextView view = TextView;
        if (view is null || _owner.Diff is null || !view.VisualLinesValid)
        {
            return null;
        }

        VisualLine visualLine = view.GetVisualLineFromVisualTop(position.Y + view.VerticalOffset);
        return visualLine is not null && _owner.RowAt(visualLine.FirstDocumentLine.LineNumber) is { } row
            ? (visualLine.FirstDocumentLine.LineNumber, row)
            : null;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        (int DocumentLine, DiffRow Row)? under = RowUnder(e.GetPosition(this));
        int? hover = under?.DocumentLine;
        if (hover != _hoverLine)
        {
            _hoverLine = hover;
            InvalidateVisual();
        }

        // Dragging from a line selects a range on the same side.
        if (_pressed is { } start && under is { } current && DiffDocument.CommentTarget(current.Row) is { } target && target.Side == start.Side)
        {
            (int, int) selection = (Math.Min(start.DocumentLine, current.DocumentLine), Math.Max(start.DocumentLine, current.DocumentLine));
            if (_owner.GutterSelection != selection)
            {
                _owner.GutterSelection = selection;
                _owner.TextView.InvalidateLayer(KnownLayer.Background);
            }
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
        if (RowUnder(e.GetPosition(this)) is not { } under)
        {
            return;
        }

        DiffRow row = under.Row;
        if (row.NewNumber > 0 && _owner.Markers.FirstOrDefault(m => m.NewLine == row.NewNumber) is { } marker && e.GetPosition(this).X <= MarkerWidth)
        {
            MarkerClicked?.Invoke(marker.Id);
            e.Handled = true;
            return;
        }

        if (row.NewNumber > 0 && _owner.Markers.FirstOrDefault(m => m.NewLine == row.NewNumber) is { } lineMarker && !_owner.AllowComments)
        {
            MarkerClicked?.Invoke(lineMarker.Id);
            e.Handled = true;
            return;
        }

        if (!_owner.AllowComments || DiffDocument.CommentTarget(row) is not { } target)
        {
            return;
        }

        // Shift-click extends from the last line clicked, on the same side of the same file.
        if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && _lastTarget is { } previous && previous.Path == _owner.Diff?.Path && previous.Side == target.Side)
        {
            _owner.GutterSelection = null;
            _owner.TextView.InvalidateLayer(KnownLayer.Background);
            CommentRequested?.Invoke(new LineCommentRequest(target.Side, target.Line, previous.Line));
            e.Handled = true;
            return;
        }

        _pressed = (target.Side, target.Line, under.DocumentLine);
        _owner.GutterSelection = (under.DocumentLine, under.DocumentLine);
        _owner.TextView.InvalidateLayer(KnownLayer.Background);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_pressed is not { } start)
        {
            return;
        }

        _pressed = null;
        e.Pointer.Capture(null);
        int end = RowUnder(e.GetPosition(this)) is { } under && DiffDocument.CommentTarget(under.Row) is { } target && target.Side == start.Side
            ? target.Line
            : start.Line;
        _owner.GutterSelection = null;
        _owner.TextView.InvalidateLayer(KnownLayer.Background);
        _lastTarget = (_owner.Diff?.Path, start.Side, end);
        CommentRequested?.Invoke(new LineCommentRequest(start.Side, end, end == start.Line ? null : start.Line));
        e.Handled = true;
    }

    private FormattedText Text(string text, IBrush brush) =>
        new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, _owner.CodeTypeface, _owner.CodeFontSize - 1, brush);

    private FormattedText Measure(string text) => Text(text, Brushes.Transparent);

    private void DrawRight(DrawingContext context, string text, double right, double y, IBrush brush)
    {
        FormattedText formatted = Text(text, brush);
        context.DrawText(formatted, new Point(right - formatted.Width, y));
    }

    private static StreamGeometry Triangle(Point c, double s) => Polygon(
        new Point(c.X, c.Y - (s * 0.6)), new Point(c.X + (s * 0.6), c.Y + (s * 0.45)), new Point(c.X - (s * 0.6), c.Y + (s * 0.45)));

    private static StreamGeometry Diamond(Point c, double s) => Polygon(
        new Point(c.X, c.Y - (s / 2)), new Point(c.X + (s / 2), c.Y), new Point(c.X, c.Y + (s / 2)), new Point(c.X - (s / 2), c.Y));

    private static StreamGeometry Octagon(Point c, double s)
    {
        double r = s / 2;
        double k = r * 0.414;
        return Polygon(
            new Point(c.X - k, c.Y - r), new Point(c.X + k, c.Y - r), new Point(c.X + r, c.Y - k), new Point(c.X + r, c.Y + k),
            new Point(c.X + k, c.Y + r), new Point(c.X - k, c.Y + r), new Point(c.X - r, c.Y + k), new Point(c.X - r, c.Y - k));
    }

    private static StreamGeometry Check(Point c, double s)
    {
        StreamGeometry geometry = new();
        using StreamGeometryContext ctx = geometry.Open();
        ctx.BeginFigure(new Point(c.X - (s / 2), c.Y), false);
        ctx.LineTo(new Point(c.X - (s / 8), c.Y + (s / 2.5)));
        ctx.LineTo(new Point(c.X + (s / 2), c.Y - (s / 2.5)));
        ctx.EndFigure(false);
        return geometry;
    }

    private static StreamGeometry Polygon(params Point[] points)
    {
        StreamGeometry geometry = new();
        using StreamGeometryContext ctx = geometry.Open();
        ctx.BeginFigure(points[0], true);
        foreach (Point p in points.Skip(1))
        {
            ctx.LineTo(p);
        }

        ctx.EndFigure(true);
        return geometry;
    }
}
