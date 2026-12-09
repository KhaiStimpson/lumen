using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Folding;
using AvaloniaEdit.Rendering;

namespace Lumen.App.Diff.Outline;

/// <summary>
/// Code folding in the full-file view ("outlining", as Visual Studio calls it): collapse a type, member, block,
/// region or comment to its first line and a "⋯ N lines" summary. Chevrons in their own narrow margin; Ctrl+M, M
/// toggles the innermost range at the caret, Ctrl+M, L toggles all, Ctrl+M, O collapses to definitions.
/// Not to be confused with the mechanical-change badges (<see cref="DiffFold"/>), which are review cards that hide
/// changed lines proven boilerplate; outlining hides unchanged structure and only ever in the full-file view.
/// </summary>
internal sealed class OutlineFolding
{
    private readonly DiffEditor _owner;
    private readonly TextArea _area;
    private readonly OutlineFoldMargin _margin;
    private FoldingManager? _manager;

    public OutlineFolding(DiffEditor owner, TextArea area)
    {
        _owner = owner;
        _area = area;
        _margin = new OutlineFoldMargin(this, owner) { IsVisible = false };
        area.LeftMargins.Add(_margin);
    }

    public bool IsActive => _manager is not null;

    public IEnumerable<FoldingSection> Sections => _manager?.AllFoldings ?? [];

    /// <summary>Drops the foldings; call before the editor's document is replaced.</summary>
    public void Detach()
    {
        if (_manager is not null)
        {
            FoldingManager.Uninstall(_manager);
            _manager = null;
        }

        _margin.IsVisible = false;
    }

    /// <summary>Shows <paramref name="structure"/>'s fold ranges; <paramref name="documentLines"/> maps file line - 1 to document line.</summary>
    public void Apply(CodeStructure structure, IReadOnlyList<int> documentLines)
    {
        TextDocument document = _area.Document;
        List<NewFolding> foldings = new List<NewFolding>();
        Dictionary<(int, int), StructureRange> ranges = new Dictionary<(int, int), StructureRange>();
        foreach (StructureRange range in structure.FoldRanges)
        {
            if (range.StartLine < 1 || range.EndLine > documentLines.Count)
            {
                continue;
            }

            DocumentLine startLine = document.GetLineByNumber(documentLines[range.StartLine - 1]);
            DocumentLine endLine = document.GetLineByNumber(documentLines[range.EndLine - 1]);
            if (endLine.LineNumber <= startLine.LineNumber)
            {
                continue;
            }

            if (!ranges.TryAdd((startLine.EndOffset, endLine.EndOffset), range))
            {
                continue;
            }

            foldings.Add(new NewFolding(startLine.EndOffset, endLine.EndOffset)
            {
                Name = Summary(range),
                IsDefinition = range.Kind is StructureKind.Member or StructureKind.Type,
            });
        }

        if (foldings.Count == 0)
        {
            Detach();
            return;
        }

        if (_manager is null)
        {
            _manager = FoldingManager.Install(_area);

            // Install adds AvaloniaEdit's own +/- margin; the chevron margin replaces it. It stays in the tree, hidden:
            // the folding manager collapses lines through the text view that margin is attached to.
            foreach (FoldingMargin margin in _area.LeftMargins.OfType<FoldingMargin>())
            {
                margin.IsVisible = false;
            }
        }

        FoldingElementGenerator.TextBrush = _owner.Brush("Text.Secondary");
        _manager.UpdateFoldings(foldings.OrderBy(f => f.StartOffset), -1);
        foreach (FoldingSection section in _manager.AllFoldings)
        {
            section.Tag = ranges.GetValueOrDefault((section.StartOffset, section.EndOffset));
        }

        _margin.IsVisible = true;
        _margin.InvalidateVisual();
    }

    /// <summary>"⋯ 12 lines": what a folded range shows after its first line.</summary>
    public static string Summary(StructureRange range) =>
        string.Create(CultureInfo.InvariantCulture, $"⋯ {range.HiddenLines} {(range.HiddenLines == 1 ? "line" : "lines")}");

    /// <summary>Foldings that start on document line <paramref name="line"/> (their header line).</summary>
    public IEnumerable<FoldingSection> StartingOn(int line)
    {
        if (_manager is null || line < 1 || line > _area.Document.LineCount)
        {
            return [];
        }

        return _manager.GetFoldingsAt(_area.Document.GetLineByNumber(line).EndOffset);
    }

    /// <summary>Ctrl+M, M: the innermost range the caret is in (or whose header it is on) folds or opens.</summary>
    public bool ToggleAtCaret()
    {
        if (_manager is null)
        {
            return false;
        }

        DocumentLine line = _area.Document.GetLineByOffset(_area.Caret.Offset);
        FoldingSection? section = StartingOn(line.LineNumber).FirstOrDefault()
            ?? _manager.GetFoldingsContaining(line.Offset).LastOrDefault()
            ?? _manager.GetFoldingsContaining(line.EndOffset).LastOrDefault();
        if (section is null)
        {
            return false;
        }

        section.IsFolded = !section.IsFolded;
        _margin.InvalidateVisual();
        return true;
    }

    /// <summary>Ctrl+M, L: fold everything, or open everything if anything is folded.</summary>
    public bool ToggleAll()
    {
        if (_manager is null)
        {
            return false;
        }

        bool fold = !_manager.AllFoldings.Any(f => f.IsFolded);
        foreach (FoldingSection section in _manager.AllFoldings)
        {
            section.IsFolded = fold;
        }

        _margin.InvalidateVisual();
        return true;
    }

    /// <summary>Ctrl+M, O: members, comments and imports fold; types and namespaces stay open.</summary>
    public bool CollapseToDefinitions()
    {
        if (_manager is null)
        {
            return false;
        }

        foreach (FoldingSection section in _manager.AllFoldings)
        {
            section.IsFolded = section.Tag is StructureRange { Kind: StructureKind.Member or StructureKind.Comment or StructureKind.Imports or StructureKind.Region };
        }

        _margin.InvalidateVisual();
        return true;
    }

    /// <summary>Opens any folded range hiding document line <paramref name="line"/> (go to line, find, reveal).</summary>
    public void Unfold(int line)
    {
        if (_manager is null || line < 1 || line > _area.Document.LineCount)
        {
            return;
        }

        int offset = _area.Document.GetLineByNumber(line).Offset;
        foreach (FoldingSection section in _manager.GetFoldingsContaining(offset).Where(s => s.IsFolded && s.StartOffset < offset))
        {
            section.IsFolded = false;
        }

        _margin.InvalidateVisual();
    }

    internal void Toggle(FoldingSection section)
    {
        section.IsFolded = !section.IsFolded;
        _margin.InvalidateVisual();
    }
}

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
        Pen quiet = new Pen(_owner.Brush("Text.Secondary"), 1.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        Pen strong = new Pen(_owner.Brush("Text.Primary"), 1.5, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
        foreach (VisualLine line in view.VisualLines)
        {
            int number = line.FirstDocumentLine.LineNumber;
            if (_folding.StartingOn(number).FirstOrDefault() is not { } section)
            {
                continue;
            }

            double height = Math.Min(line.Height, view.DefaultLineHeight);
            Point centre = new Point(MarginWidth / 2, line.VisualTop - view.VerticalOffset + (height / 2));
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
