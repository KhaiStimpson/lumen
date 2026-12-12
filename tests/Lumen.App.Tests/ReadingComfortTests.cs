using Avalonia;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>The editor's reading comfort on its own: word marks, tabs, wrap, occurrences.</summary>
public sealed class ReadingComfortTests
{
    private static DiffDocument Pair() => DiffDocument.Build(
        EditorHost.Diff(
            "src/Orders.cs",
            (DiffLineKind.Context, 1, 1, "{"),
            (DiffLineKind.Removed, 2, 0, "    var order = await _orderService.GetOrder(id, cancellationToken);"),
            (DiffLineKind.Added, 0, 2, "    var order = await _orderService.GetOrderAsync(id, cancellationToken);"),
            (DiffLineKind.Context, 3, 3, "}")),
        Array.Empty<CardAnchor>());

    private static Rect SegmentRect(DiffEditor editor, int documentLine, LineSpan segment)
    {
        DocumentLine line = editor.TextView.Document!.GetLineByNumber(documentLine);
        Rect rect = BackgroundGeometryBuilder.GetRectsForSegment(editor.TextView, new TextSegment { StartOffset = line.Offset + segment.Column, Length = segment.Length }).First();
        return new Rect(editor.TextView.TranslatePoint(rect.TopLeft, Avalonia.Controls.TopLevel.GetTopLevel(editor)!)!.Value, rect.Size);
    }

    [AvaloniaFact]
    public async Task ChangedWordsArePaintedStrongerThanTheirLine()
    {
        using EditorHost host = await EditorHost.OpenAsync(Pair());
        DiffEditor editor = host.Editor;
        int added = editor.Diff!.DocumentLineForNewLine(2)!.Value;
        LineSpan segment = editor.Diff.WordChangesAt(added).Single();
        Rect rect = SegmentRect(editor, added, segment);

        Color word = ThemeColour(editor, "Gauge.DiffAddWord");
        Color line = ThemeColour(editor, "Gauge.DiffAdd");
        Assert.Equal(word, host.PixelAt(new Point(rect.Left + 1, rect.Top + 1)));
        Assert.Equal(line, host.PixelAt(new Point(rect.Left - 30, rect.Top + 1)));
        host.Capture("60-word-diff.png");
    }

    [AvaloniaFact]
    public async Task TabsAreDrawnToTabStopsButStayOneColumn()
    {
        DiffDocument document = DiffDocument.Build(
            EditorHost.Diff("tools/total.js", (DiffLineKind.Context, 1, 1, "function f() {"), (DiffLineKind.Context, 2, 2, "\treturn 1;"), (DiffLineKind.Context, 3, 3, "}")),
            Array.Empty<CardAnchor>());
        using EditorHost host = await EditorHost.OpenAsync(document);
        DiffEditor editor = host.Editor;
        TextView view = editor.TextView;
        int line = document.DocumentLineForNewLine(2)!.Value;

        double XOf(int column)
        {
            view.EnsureVisualLines();
            VisualLine visual = view.GetOrConstructVisualLine(view.Document!.GetLineByNumber(line));
            return visual.GetVisualPosition(visual.GetVisualColumn(column), VisualYPosition.LineTop).X;
        }

        double space = XOf(1) / 4;
        Assert.True(space > 0);
        Assert.Equal(4 * space, XOf(1), 1);

        // The tab width is a preference.
        CodeAreaSettings.Current.TabSize = 8;
        await Fixture.PumpAsync();
        try
        {
            Assert.Equal(2 * 4 * space, XOf(1), 1);
        }
        finally
        {
            CodeAreaSettings.Current.TabSize = CodeAreaSettings.DefaultTabSize;
        }

        // The "r" after the tab is column 1 of the file's line.
        int r = view.Document!.GetLineByNumber(line).Offset + 1;
        Assert.Equal('r', view.Document.GetCharAt(r));
        Assert.Equal(new FilePosition(LineSide.Right, 2, 1), editor.ToFilePosition(new DocumentPosition(line, 1)));
    }

    [AvaloniaFact]
    public async Task ZoomScalesTheCodeAndTheGutterTogether()
    {
        using EditorHost host = await EditorHost.OpenAsync(Pair());
        DiffEditor editor = host.Editor;
        DiffGutterMargin gutter = editor.TextEditor.TextArea.LeftMargins.OfType<DiffGutterMargin>().Single();
        double width = gutter.Bounds.Width;
        double lineHeight = editor.TextView.DefaultLineHeight;
        try
        {
            CodeAreaSettings.Current.Zoom = 200;
            await Fixture.PumpAsync(5);
            Assert.Equal(24, editor.CodeFontSize, 1);
            Assert.True(gutter.Bounds.Width > width * 1.3, $"gutter {gutter.Bounds.Width} vs {width}, font {editor.CodeFontSize}, desired {gutter.DesiredSize.Width}");
            editor.TextView.EnsureVisualLines();
            Assert.True(editor.TextView.DefaultLineHeight > lineHeight * 1.7, $"line height {editor.TextView.DefaultLineHeight} vs {lineHeight}, view font {Avalonia.Controls.Documents.TextElement.GetFontSize(editor.TextView)}, area {editor.TextEditor.TextArea.FontSize}");

            // Steps follow Visual Studio's feel and stop at the ends.
            Assert.Equal(250, CodeAreaSettings.Step(200, +1));
            Assert.Equal(300, CodeAreaSettings.Step(300, +1));
            Assert.Equal(50, CodeAreaSettings.Step(50, -1));
            Assert.Equal(90, CodeAreaSettings.Step(100, -1));
            CodeAreaSettings.Current.Zoom = 900;
            Assert.Equal(300, CodeAreaSettings.Current.Zoom);
        }
        finally
        {
            CodeAreaSettings.Current.ResetZoom();
            await Fixture.PumpAsync();
        }

        Assert.Equal(12, editor.CodeFontSize, 1);
    }

    [AvaloniaFact]
    public async Task WordWrapWrapsLongLinesInsteadOfScrolling()
    {
        string longLine = "    var summary = " + string.Join(" + ", Enumerable.Range(1, 40).Select(i => $"part{i}")) + ";";
        DiffDocument document = DiffDocument.Build(
            EditorHost.Diff("src/Long.cs", (DiffLineKind.Context, 1, 1, "{"), (DiffLineKind.Added, 0, 2, longLine), (DiffLineKind.Context, 2, 3, "}")),
            Array.Empty<CardAnchor>());
        using EditorHost host = await EditorHost.OpenAsync(document, width: 700);
        DiffEditor editor = host.Editor;
        DocumentLine line = editor.TextView.Document!.GetLineByNumber(document.DocumentLineForNewLine(2)!.Value);
        int Rows()
        {
            editor.TextView.EnsureVisualLines();
            return editor.TextView.GetOrConstructVisualLine(line).TextLines.Count;
        }

        Assert.Equal(1, Rows());
        editor.WordWrap = true;
        await Fixture.PumpAsync();
        Assert.True(Rows() > 1);
        Assert.True(editor.TextEditor.WordWrap);
        host.Capture("61-word-wrap.png");

        // The next row's number sits under the wrapped line, not beside its continuation.
        double next = editor.TextView.GetVisualTopByDocumentLine(line.LineNumber + 1);
        Assert.True(next >= editor.TextView.DefaultLineHeight * (1 + Rows()) - 1);

        editor.WordWrap = false;
        await Fixture.PumpAsync();
        Assert.Equal(1, Rows());
    }

    [AvaloniaFact]
    public async Task TheWordAtTheCaretLightsUpItsOtherOccurrences()
    {
        DiffDocument document = DiffDocument.Build(
            EditorHost.Diff(
                "src/Order.cs",
                (DiffLineKind.Context, 1, 1, "var order = Load();"),
                (DiffLineKind.Added, 0, 2, "order.Total = order.Lines.Sum();"),
                (DiffLineKind.Context, 2, 3, "Save(order); // reorder is not order"),
                (DiffLineKind.Context, 3, 4, "Orders.Add(order);")),
            Array.Empty<CardAnchor>());
        using EditorHost host = await EditorHost.OpenAsync(document);
        DiffEditor editor = host.Editor;
        Caret caret = editor.TextEditor.TextArea.Caret;
        caret.Line = 2;
        caret.Column = 7;
        await Fixture.WaitUntilAsync(() => editor.OccurrenceWord == "order");

        // Whole words only, case-sensitive: "reorder" and "Orders" don't count.
        Assert.Equal(6, editor.Occurrences.Count);
        Assert.All(editor.Occurrences, o => Assert.Equal("order", editor.TextView.Document!.GetText(editor.TextView.Document.GetLineByNumber(o.DocumentLine).Offset + o.Column, o.Length)));
        host.Capture("62-occurrences.png");

        // Ctrl+Shift+Down's step: on to the next one, wrapping at the end.
        Assert.True(editor.StepOccurrence(+1));
        Assert.Equal(new DocumentPosition(3, 0), editor.CaretPosition);
        Assert.True(editor.StepOccurrence(+1));
        Assert.Equal(new DocumentPosition(3, 14), editor.CaretPosition);
        Assert.True(editor.StepOccurrence(-1));
        Assert.Equal(new DocumentPosition(3, 0), editor.CaretPosition);

        // A selection decides at once, and it holds once the caret's own pause has passed.
        int orders = editor.TextView.Document!.GetLineByNumber(5).Offset;
        editor.TextEditor.TextArea.SelectLikeAReader(orders, orders + 6);
        Assert.Equal("Orders", editor.OccurrenceWord);
        await Fixture.PumpForAsync(OccurrenceHighlighter.Delay * 2);
        Assert.Equal("Orders", editor.OccurrenceWord);
        Assert.Single(editor.Occurrences);
    }

    private const string Service = """
        using System;
        using System.Linq;
        using System.Text;

        namespace Shop.Web.Services;

        public sealed class OrderTotals
        {
            private readonly ITaxRates _rates;

            public OrderTotals(ITaxRates rates)
            {
                _rates = rates;
            }

            public decimal Total(Order order)
            {
                var subtotal = order.Lines.Sum(l => l.Price);
                if (subtotal == 0)
                {
                    return 0;
                }

                var tax = subtotal * _rates.For(order.Region);
                var discount = order.Discount;
                var total = subtotal + tax - discount;
                return Math.Round(total, 2);
            }

            public decimal Tax(Order order)
            {
                return Total(order) * 0.2m;
            }
        }
        """;

    [AvaloniaFact]
    public async Task FullFileViewOutlinesAndCollapsesToDefinitions()
    {
        DiffDocument document = EditorHost.FullFile("src/OrderTotals.cs", Service);
        Assert.True(document.IsFullFile);
        using EditorHost host = await EditorHost.OpenAsync(document, height: 700);
        DiffEditor editor = host.Editor;
        await Fixture.WaitUntilAsync(() => editor.Structure.Ranges.Count > 0);
        Assert.True(editor.Outlining.IsActive);
        Assert.True(editor.TextEditor.TextArea.LeftMargins.OfType<Lumen.App.Diff.Outline.OutlineFoldMargin>().Single().IsVisible);
        int lines = editor.TextView.Document!.LineCount;

        Assert.True(editor.CollapseToDefinitions());
        await Fixture.PumpAsync();
        List<string> folded = editor.Outlining.Sections.Where(s => s.IsFolded).Select(s => s.Title).ToList();
        Assert.Contains("⋯ 3 lines", folded); // the constructor
        Assert.Contains("⋯ 12 lines", folded); // Total()
        Assert.Contains("⋯ 2 lines", folded); // the usings
        Assert.DoesNotContain(editor.Outlining.Sections, s => s.IsFolded && s.Tag is Lumen.App.Diff.Outline.StructureRange { Kind: Lumen.App.Diff.Outline.StructureKind.Type });
        editor.TextView.EnsureVisualLines();
        Assert.True(editor.TextView.VisualLines.Count < lines - 10, "collapsed lines leave the view");
        host.Capture("63-outlining.png");

        // Going to a line inside a collapsed member opens it.
        int inside = document.DocumentLineForNewLine(24)!.Value;
        await editor.GoToDocumentLineAsync(inside, null);
        Assert.Equal(24, editor.CaretPosition.Line);
        Assert.Equal(inside, editor.FlashLine);
        Assert.DoesNotContain(editor.Outlining.Sections, s => s.IsFolded && s.Title == "⋯ 12 lines");

        // Ctrl+M, L opens everything that is still folded, then folds everything.
        Assert.True(editor.ToggleAllOutlining());
        Assert.All(editor.Outlining.Sections, s => Assert.False(s.IsFolded));
        Assert.True(editor.ToggleAllOutlining());
        Assert.All(editor.Outlining.Sections, s => Assert.True(s.IsFolded));
    }

    [AvaloniaFact]
    public async Task TheStickyHeaderNamesTheEnclosingTypeAndMember()
    {
        using EditorHost host = await EditorHost.OpenAsync(EditorHost.FullFile("src/OrderTotals.cs", Service), height: 260);
        DiffEditor editor = host.Editor;
        await Fixture.WaitUntilAsync(() => editor.Structure.Ranges.Count > 0);
        Assert.Empty(editor.StickyScopes);

        await editor.RevealDocumentLineAtTopAsync(editor.Diff!.DocumentLineForNewLine(24)!.Value, null);
        await Fixture.PumpAsync(5);
        Assert.Equal(["class OrderTotals", "Total()"], editor.StickyScopes.Select(s => s.Name));
        host.Capture("64-sticky-header.png");

        // Changes-only documents have no structure.
        editor.Diff = Pair();
        await Fixture.PumpAsync();
        Assert.Empty(editor.Structure.Ranges);
        Assert.Empty(editor.StickyScopes);
        Assert.False(editor.Outlining.IsActive);
    }

    [AvaloniaFact]
    public async Task PointerAndCaretPositionsMapToTheFile()
    {
        using EditorHost host = await EditorHost.OpenAsync(Pair());
        DiffEditor editor = host.Editor;
        int removed = editor.Diff!.DocumentLineForOldLine(2)!.Value;
        int added = editor.Diff.DocumentLineForNewLine(2)!.Value;
        Assert.Equal(new FilePosition(LineSide.Left, 2, 4), editor.ToFilePosition(new DocumentPosition(removed, 4)));
        Assert.Equal(new FilePosition(LineSide.Right, 2, 4), editor.ToFilePosition(new DocumentPosition(added, 4)));
        Assert.Null(editor.ToFilePosition(new DocumentPosition(1, 0))); // the hunk header
        Assert.Equal(new DocumentPosition(added, 9), editor.ToDocumentPosition(new FilePosition(LineSide.Right, 2, 9)));

        // A point over "var" on the added line.
        Rect rect = SegmentRect(editor, added, new LineSpan(4, 3));
        Point point = Avalonia.Controls.TopLevel.GetTopLevel(editor)!.TranslatePoint(rect.Center, editor)!.Value;
        Assert.Equal(new DocumentPosition(added, 5), editor.DocumentPositionAt(point));
    }

    private static Color ThemeColour(DiffEditor editor, string key) => ((ISolidColorBrush)editor.Brush(key)).Color;
}
