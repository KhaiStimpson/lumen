using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;
using AvaloniaEdit;
using AvaloniaEdit.Document;
using AvaloniaEdit.Rendering;
using AvaloniaEdit.TextMate;
using Lumen.App.Motion;

namespace Lumen.App.Diff;

/// <summary>
/// Read-only unified diff built on AvaloniaEdit: virtualised, syntax highlighted, selectable, with a
/// custom gutter, diff backgrounds, a focus range and inline review cards hosted on placeholder lines.
/// </summary>
public sealed partial class DiffEditor : UserControl
{
    public static readonly StyledProperty<DiffDocument?> DiffProperty =
        AvaloniaProperty.Register<DiffEditor, DiffDocument?>(nameof(Diff));

    public static readonly StyledProperty<IReadOnlyList<GutterMarker>> MarkersProperty =
        AvaloniaProperty.Register<DiffEditor, IReadOnlyList<GutterMarker>>(nameof(Markers), []);

    public static readonly StyledProperty<(int Start, int End)?> FocusRangeProperty =
        AvaloniaProperty.Register<DiffEditor, (int Start, int End)?>(nameof(FocusRange));

    public static readonly StyledProperty<bool> ShowCardsProperty =
        AvaloniaProperty.Register<DiffEditor, bool>(nameof(ShowCards), true);

    /// <summary>Split view: which side's line numbers this editor's gutter shows (null shows both).</summary>
    public static readonly StyledProperty<LineSide?> NumberSideProperty =
        AvaloniaProperty.Register<DiffEditor, LineSide?>(nameof(NumberSide));

    /// <summary>Show the gutter's "+" so any diff line can be commented on (off for read-only views).</summary>
    public static readonly StyledProperty<bool> AllowCommentsProperty =
        AvaloniaProperty.Register<DiffEditor, bool>(nameof(AllowComments), true);

    public static readonly StyledProperty<IReadOnlyList<FindMatch>> FindMatchesProperty =
        AvaloniaProperty.Register<DiffEditor, IReadOnlyList<FindMatch>>(nameof(FindMatches), []);

    public static readonly StyledProperty<FindMatch?> CurrentFindMatchProperty =
        AvaloniaProperty.Register<DiffEditor, FindMatch?>(nameof(CurrentFindMatch));

    /// <summary>Show the overview ruler (off for the base side of the split view, which follows the head side).</summary>
    public static readonly StyledProperty<bool> ShowRulerProperty =
        AvaloniaProperty.Register<DiffEditor, bool>(nameof(ShowRuler), true);

    private readonly TextEditor _editor;
    private readonly DiffBackgroundRenderer _background;
    private readonly DiffGutterMargin _gutter;
    private readonly ReviewCardGenerator _cards;
    private readonly TextMate.Installation _syntax;
    private readonly DiffOverviewRuler _ruler;
    private CancellationTokenSource? _scroll;
    private int? _pendingNewLine;

    public DiffEditor()
    {
        _editor = new HostingTextEditor
        {
            IsReadOnly = true,
            ShowLineNumbers = false,
            WordWrap = false,
            HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Auto,
            // The overview ruler is the vertical scrollbar.
            VerticalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Hidden,
            Background = Brushes.Transparent,
            Padding = new Thickness(0, 4, 0, 24),
        };
        _editor.Bind(TextEditor.FontFamilyProperty, this.GetResourceObservable("Gauge.Mono"));
        _editor.Bind(TextEditor.FontSizeProperty, this.GetResourceObservable("CodeFontSize"));
        _editor.Options.EnableHyperlinks = false;
        _editor.Options.EnableEmailHyperlinks = false;
        _editor.Options.HighlightCurrentLine = false;
        _editor.Options.AllowScrollBelowDocument = false;
        _editor.TextArea.TextView.Margin = new Thickness(10, 0, 0, 0);

        TextView view = _editor.TextArea.TextView;
        _background = new DiffBackgroundRenderer(this);
        view.BackgroundRenderers.Add(_background);
        view.BackgroundRenderers.Add(new FindRenderer(this));
        view.LineTransformers.Add(new HunkHeaderColorizer(this));
        _cards = new ReviewCardGenerator(this);
        view.ElementGenerators.Add(_cards);

        _gutter = new DiffGutterMargin(this);
        _editor.TextArea.LeftMargins.Insert(0, _gutter);
        _gutter.MarkerClicked += id => MarkerClicked?.Invoke(this, id);
        _gutter.CommentRequested += request => LineCommentRequested?.Invoke(this, request);

        _syntax = SyntaxThemes.Install(_editor, null);
        _ruler = new DiffOverviewRuler(this);
        Grid layout = new() { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Panel codeHost = new();
        codeHost.Children.Add(_editor);
        layout.Children.Add(codeHost);
        Grid.SetColumn(_ruler, 1);
        layout.Children.Add(_ruler);
        Content = layout;
        view.ScrollOffsetChanged += (_, _) =>
        {
            Scrolled?.Invoke(this, _editor.VerticalOffset);
            _ruler.InvalidateVisual();
        };

        // Card heights settle as they render, which moves everything below them on the map.
        view.VisualLinesChanged += (_, _) => _ruler.InvalidateVisual();

        view.SizeChanged += (_, _) =>
        {
            _cards.UpdateWidths(view.Bounds.Width);
            ApplyPendingReveal();
        };
        ActualThemeVariantChanged += (_, _) => view.Redraw();
        InitialiseReading(codeHost);
        InitialiseSymbols();
    }

    public event EventHandler<string>? MarkerClicked;

    public event EventHandler<LineCommentRequest>? LineCommentRequested;

    /// <summary>The change navigated to (index into <see cref="DiffDocument.Changes"/>, -1 for none) moved.</summary>
    public event EventHandler<int>? CurrentChangeChanged;

    public bool ShowRuler
    {
        get => GetValue(ShowRulerProperty);
        set => SetValue(ShowRulerProperty, value);
    }

    /// <summary>The change last stepped or jumped to, or -1.</summary>
    public int CurrentChange => _ruler.CurrentChange;

    public LineSide? NumberSide
    {
        get => GetValue(NumberSideProperty);
        set => SetValue(NumberSideProperty, value);
    }

    public bool AllowComments
    {
        get => GetValue(AllowCommentsProperty);
        set => SetValue(AllowCommentsProperty, value);
    }

    public IReadOnlyList<FindMatch> FindMatches
    {
        get => GetValue(FindMatchesProperty);
        set => SetValue(FindMatchesProperty, value);
    }

    public FindMatch? CurrentFindMatch
    {
        get => GetValue(CurrentFindMatchProperty);
        set => SetValue(CurrentFindMatchProperty, value);
    }

    /// <summary>Document lines being selected in the gutter for a range comment.</summary>
    internal (int Start, int End)? GutterSelection { get; set; }

    /// <summary>The scroll position, so a side-by-side partner can follow.</summary>
    public double VerticalOffset => _editor.VerticalOffset;

    public event EventHandler<double>? Scrolled;

    /// <summary>Follows a partner editor's scroll (split view).</summary>
    public void ScrollTo(double offset)
    {
        if (Math.Abs(offset - _editor.VerticalOffset) > 0.5)
        {
            SetVerticalOffset(offset);
        }
    }

    /// <summary>Scrolls to a card (a thread, a draft) if this document has it.</summary>
    public Task<bool> RevealCardAsync(string cardId, IMotionService? motion)
    {
        if (Diff?.CardLine(cardId) is not { } line)
        {
            return Task.FromResult(false);
        }

        return RevealDocumentLineAsync(Math.Max(1, line - 1), motion).ContinueWith(_ => true, TaskScheduler.FromCurrentSynchronizationContext());
    }

    public Task RevealLineAsync(LineSide side, int line, IMotionService? motion) =>
        side == LineSide.Left && Diff?.DocumentLineForOldLine(line) is { } documentLine
            ? RevealDocumentLineAsync(documentLine, motion)
            : RevealLineAsync(line, motion);

    public DiffDocument? Diff
    {
        get => GetValue(DiffProperty);
        set => SetValue(DiffProperty, value);
    }

    public IReadOnlyList<GutterMarker> Markers
    {
        get => GetValue(MarkersProperty);
        set => SetValue(MarkersProperty, value);
    }

    /// <summary>Head-side line range to emphasise (the current review point's code).</summary>
    public (int Start, int End)? FocusRange
    {
        get => GetValue(FocusRangeProperty);
        set => SetValue(FocusRangeProperty, value);
    }

    public bool ShowCards
    {
        get => GetValue(ShowCardsProperty);
        set => SetValue(ShowCardsProperty, value);
    }

    /// <summary>Builds (or returns a cached) inline card for a review point id.</summary>
    public Func<string, Control?>? CardFactory { get; set; }

    public TextView TextView => _editor.TextArea.TextView;

    internal ReviewCardGenerator Cards => _cards;

    public Control? CardFor(string id) => _cards.Existing(id);

    protected override void OnLoaded(Avalonia.Interactivity.RoutedEventArgs e)
    {
        base.OnLoaded(e);
        ApplyPendingReveal();
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        OnReadingPropertyChanged(change);
        OnSymbolsPropertyChanged(change);
        if (change.Property == DiffProperty)
        {
            DiffDocument? diff = Diff;
            DiffDocument? old = change.OldValue as DiffDocument;
            bool samePath = old is not null && old.Path == diff?.Path;

            // The lines on screen are still the old document's: read the anchor through its rows, not the new one's.
            (int NewLine, double ScreenY)? anchor = samePath ? TopAnchor(old!) : null;

            // So is the caret: re-rendering the same file keeps it on the same line of the file, not line 1.
            DiffRow? caretRow = samePath ? old!.RowAt(_editor.TextArea.Caret.Line) : null;
            int caretColumn = _editor.TextArea.Caret.Column;
            _cards.Reset();
            EndHover();
            SetLink(null);

            // Re-rendering the same file (cards, full-file toggle) keeps the runs, so the reader stays on their change.
            SetCurrentChange(samePath && CurrentChange < (diff?.Changes.Count ?? 0) ? CurrentChange : -1);
            OnDocumentReplacing();
            _editor.Document = new TextDocument(diff?.Text ?? "");
            OnDocumentReplaced();
            SyntaxThemes.SetLanguage(_syntax, diff?.Path);
            SetVerticalOffset(0);
            if (anchor is null)
            {
                _editor.ScrollToHorizontalOffset(0);
            }

            _gutter.InvalidateMeasure();
            if (caretRow is not null && diff is not null
                && (caretRow.Kind == DiffRowKind.Removed ? diff.DocumentLineFor(LineSide.Left, caretRow.OldNumber) : diff.DocumentLineFor(LineSide.Right, caretRow.NewNumber)) is { } caretLine
                && caretLine >= 1 && caretLine <= _editor.Document.LineCount)
            {
                _editor.TextArea.Caret.Line = caretLine;
                _editor.TextArea.Caret.Column = caretColumn;
            }

            ApplyPendingReveal();
            RestoreAnchor(anchor);
        }
        else if (change.Property == NumberSideProperty)
        {
            _gutter.InvalidateMeasure();
        }
        else if (change.Property == ShowRulerProperty)
        {
            _ruler.IsVisible = ShowRuler;
        }
        else if (change.Property == MarkersProperty || change.Property == FocusRangeProperty || change.Property == ShowCardsProperty
            || change.Property == FindMatchesProperty || change.Property == CurrentFindMatchProperty || change.Property == AllowCommentsProperty)
        {
            _gutter.InvalidateVisual();
            _ruler.InvalidateVisual();
            TextView.Redraw();
        }
    }

    /// <summary>
    /// Moves to the next (+1) or previous (-1) change: after the one last stepped to, or else after what's at the top
    /// of the view. False when there is none that way (the caller may move to another file).
    /// </summary>
    public bool StepChange(int direction, IMotionService? motion)
    {
        if (Diff is not { Changes.Count: > 0 } diff)
        {
            return false;
        }

        // Not stepping yet (or scrolled away): next is the first change below the top of the view, previous the last
        // one above the reading line, where a revealed change lands a fifth of the way down.
        TextView.EnsureVisualLines();
        double offset = _editor.VerticalOffset;
        int top = offset <= 0 ? 0 : TextView.GetDocumentLineByVisualTop(offset)?.LineNumber ?? 0;
        int reading = TextView.GetDocumentLineByVisualTop(offset + (TextView.Bounds.Height * 0.22))?.LineNumber ?? 1;
        int current = CurrentChange >= 0 && CurrentChange < diff.Changes.Count && IsOnScreen(diff.Changes[CurrentChange]) ? CurrentChange : -1;
        int target = direction > 0
            ? current >= 0 ? current + 1 : IndexWhere(diff.Changes, c => c.StartLine > top, first: true)
            : current >= 0 ? current - 1 : IndexWhere(diff.Changes, c => c.StartLine < reading, first: false);

        if (target < 0 || target >= diff.Changes.Count)
        {
            return false;
        }

        JumpTo(diff.Changes[target].StartLine, target, motion);
        return true;
    }

    /// <summary>Reveals a document line (the ruler's marks); <paramref name="change"/> is the change it starts, or -1.</summary>
    public void JumpTo(int documentLine, int change, IMotionService? motion = null)
    {
        SetCurrentChange(change);
        _ = RevealDocumentLineAsync(documentLine, motion ?? App.Motion);
    }

    private void SetCurrentChange(int change)
    {
        if (_ruler.CurrentChange == change)
        {
            return;
        }

        _ruler.CurrentChange = change;
        _ruler.InvalidateVisual();
        CurrentChangeChanged?.Invoke(this, change);
    }

    private bool IsOnScreen(DiffChange change)
    {
        double top = TextView.GetVisualTopByDocumentLine(change.StartLine);
        return top >= _editor.VerticalOffset - 1 && top <= _editor.VerticalOffset + TextView.Bounds.Height;
    }

    private static int IndexWhere(IReadOnlyList<DiffChange> changes, Func<DiffChange, bool> predicate, bool first)
    {
        for (int k = 0; k < changes.Count; k++)
        {
            int i = first ? k : changes.Count - 1 - k;
            if (predicate(changes[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Scrolls so <paramref name="newLine"/> sits about a quarter of the way down the viewport. Uses the motion
    /// service's spring so navigation keeps spatial context.
    /// </summary>
    public Task RevealLineAsync(int newLine, IMotionService? motion, CancellationToken cancellationToken = default)
    {
        // Not ready yet (view attaching, or the document for this line hasn't arrived): reveal once it is.
        if (!IsLoaded || TextView.Bounds.Height <= 0 || Diff?.DocumentLineForNewLine(newLine) is not { } documentLine)
        {
            _pendingNewLine = newLine;
            ApplyPendingReveal();
            return Task.CompletedTask;
        }

        _pendingNewLine = null;
        return RevealDocumentLineAsync(documentLine, motion, cancellationToken);
    }

    /// <summary>The first head-side line on screen and how far below the top it sits.</summary>
    private (int NewLine, double ScreenY)? TopAnchor(DiffDocument shown)
    {
        // A redraw just asked for (symbols arriving, a card resized) leaves the lines invalid until the next layout; the
        // reader's place is still where they were, so build them now rather than lose it.
        if (!TextView.VisualLinesValid && TextView.Bounds.Height > 0)
        {
            TextView.EnsureVisualLines();
        }

        if (!TextView.VisualLinesValid)
        {
            return null;
        }

        foreach (VisualLine line in TextView.VisualLines)
        {
            if (shown.RowAt(line.FirstDocumentLine.LineNumber) is { NewNumber: > 0 } row)
            {
                return (row.NewNumber, line.VisualTop - TextView.VerticalOffset);
            }
        }

        return null;
    }

    /// <summary>
    /// Re-rendering the same file (full-file toggle, cards arriving) keeps the code under the reader where it was,
    /// unless a reveal is already queued.
    /// </summary>
    private void RestoreAnchor((int NewLine, double ScreenY)? anchor)
    {
        if (anchor is not { } a)
        {
            return;
        }

        // Twice: the first pass measures rows that just arrived (cards, lenses) with estimated heights; the second, after
        // they are laid out, corrects by what they really take.
        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                Restore();
                Avalonia.Threading.Dispatcher.UIThread.Post(Restore, Avalonia.Threading.DispatcherPriority.Background);
            },
            Avalonia.Threading.DispatcherPriority.Background);

        void Restore()
        {
            if (_pendingNewLine is null && Diff?.DocumentLineForNewLine(a.NewLine) is { } documentLine)
            {
                TextView.EnsureVisualLines();
                SetVerticalOffset(TextView.GetVisualTopByDocumentLine(documentLine) - a.ScreenY);
            }
        }
    }

    /// <summary>Applies a remembered reveal after the current layout pass, when positions are measurable.</summary>
    private void ApplyPendingReveal()
    {
        if (_pendingNewLine is not { } line)
        {
            return;
        }

        Avalonia.Threading.Dispatcher.UIThread.Post(
            () =>
            {
                if (_pendingNewLine == line && IsLoaded && TextView.Bounds.Height > 0 && Diff?.DocumentLineForNewLine(line) is { } documentLine)
                {
                    _pendingNewLine = null;
                    _ = RevealDocumentLineAsync(documentLine, null);
                }
            },
            Avalonia.Threading.DispatcherPriority.Background);
    }

    public Task RevealDocumentLineAsync(int documentLine, IMotionService? motion, CancellationToken cancellationToken = default) =>
        RevealDocumentLineAsync(documentLine, motion, alignTop: false, cancellationToken);

    /// <summary>Scrolls so <paramref name="documentLine"/> is the first line in view (the sticky header's names).</summary>
    public Task RevealDocumentLineAtTopAsync(int documentLine, IMotionService? motion) =>
        RevealDocumentLineAsync(documentLine, motion, alignTop: true, CancellationToken.None);

    private async Task RevealDocumentLineAsync(int documentLine, IMotionService? motion, bool alignTop, CancellationToken cancellationToken)
    {
#pragma warning disable CA1849 // Cancel (not CancelAsync) on purpose: the cancellation callbacks must run now, on this thread, before the next load starts.
        _scroll?.Cancel();
#pragma warning restore CA1849
        _scroll = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        CancellationToken token = _scroll.Token;

        // A line inside a folded range opens it first.
        _outlining.Unfold(documentLine);
        TextView.EnsureVisualLines();
        double top = TextView.GetVisualTopByDocumentLine(Math.Clamp(documentLine, 1, Math.Max(1, _editor.Document.LineCount)));
        double viewport = TextView.Bounds.Height > 0 ? TextView.Bounds.Height : Bounds.Height;
        double max = Math.Max(0, TextView.DocumentHeight - viewport);
        double target = Math.Clamp(alignTop ? top : top - (viewport * 0.22), 0, max);

        if (motion is null)
        {
            SetVerticalOffset(target);
            return;
        }

        await motion.SpringAsync(_editor.VerticalOffset, target, SetVerticalOffset, token).ConfigureAwait(true);
    }

    /// <summary>
    /// TextEditor.ScrollToVerticalOffset is a no-op in AvaloniaEdit 12, so drive its ScrollViewer directly.
    /// </summary>
    private void SetVerticalOffset(double offset)
    {
        ScrollViewer? scrollViewer = _editor.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
        if (scrollViewer is not null)
        {
            scrollViewer.Offset = new Vector(scrollViewer.Offset.X, Math.Max(0, offset));
        }
    }

    internal DiffRow? RowAt(int documentLine) => Diff?.RowAt(documentLine);

    internal IBrush Brush(string key) => ThemeResources.Brush(this, key);

    internal Typeface CodeTypeface =>
        new(this.TryFindResource("Gauge.Mono", ActualThemeVariant, out object? f) && f is FontFamily family ? family : FontFamily.Default);

    internal double CodeFontSize => _editor.FontSize;

    /// <summary>Paints added/removed/hunk rows edge to edge, and the focus range with an accent edge.</summary>
    private sealed class DiffBackgroundRenderer(DiffEditor owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Background;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (owner.Diff is null)
            {
                return;
            }

            // A new file is all added: tinting every line says nothing, so it reads as plain code under the header's "New file".
            IBrush? added = owner.Diff.IsAllAdded ? null : owner.Brush("Gauge.DiffAdd");
            IBrush removed = owner.Brush("Gauge.DiffDel");
            IBrush hunk = owner.Brush("Gauge.DiffHunk");
            IBrush focus = owner.Brush("Gauge.DiffFocus");
            IBrush edge = owner.Brush("Gauge.DiffFocusEdge");
            (int Start, int End)? range = owner.FocusRange;
            double width = Math.Max(textView.Bounds.Width, textView.DocumentHeight > 0 ? textView.Bounds.Width : 0) + textView.HorizontalOffset;

            foreach (VisualLine line in textView.VisualLines)
            {
                DiffRow? row = owner.RowAt(line.FirstDocumentLine.LineNumber);
                if (row is null)
                {
                    continue;
                }

                double y = line.VisualTop - textView.VerticalOffset;
                Rect rect = new(-textView.HorizontalOffset - 12, y, width + 24, line.Height);
                IBrush? brush = row.Kind switch
                {
                    DiffRowKind.Added => added,
                    DiffRowKind.Removed => removed,
                    DiffRowKind.HunkHeader => hunk,
                    DiffRowKind.Filler => owner.Brush("Gauge.Bg0"),
                    _ => null,
                };

                int lineNumber = line.FirstDocumentLine.LineNumber;
                if (owner.GutterSelection is { } selection && lineNumber >= selection.Start && lineNumber <= selection.End && row.Kind != DiffRowKind.Card)
                {
                    drawingContext.FillRectangle(focus, rect);
                    drawingContext.FillRectangle(owner.Brush("Gauge.Accent"), new Rect(-textView.HorizontalOffset - 12, y, 3, line.Height));
                }
                else if (range is { } r && row.NewNumber >= r.Start && row.NewNumber <= r.End)
                {
                    drawingContext.FillRectangle(focus, rect);
                    drawingContext.FillRectangle(edge, new Rect(-textView.HorizontalOffset - 12, y, 3, line.Height));
                }
                else if (brush is not null)
                {
                    drawingContext.FillRectangle(brush, rect);
                }
            }

            owner.DrawFlash(textView, drawingContext);
        }
    }

    /// <summary>Find in file (Ctrl+F): every match tinted, the current one stronger.</summary>
    private sealed class FindRenderer(DiffEditor owner) : IBackgroundRenderer
    {
        public KnownLayer Layer => KnownLayer.Selection;

        public void Draw(TextView textView, DrawingContext drawingContext)
        {
            if (owner.FindMatches is not { Count: > 0 } matches || textView.Document is not { } document || !textView.VisualLinesValid)
            {
                return;
            }

            int first = textView.VisualLines[0].FirstDocumentLine.LineNumber;
            int last = textView.VisualLines[^1].LastDocumentLine.LineNumber;
            IBrush hit = owner.Brush("Gauge.FindMatch");
            IBrush current = owner.Brush("Gauge.FindCurrent");
            Pen currentEdge = new(owner.Brush("Gauge.FindCurrentEdge"), 1);
            foreach (FindMatch match in matches)
            {
                if (match.DocumentLine < first || match.DocumentLine > last || match.DocumentLine > document.LineCount)
                {
                    continue;
                }

                DocumentLine line = document.GetLineByNumber(match.DocumentLine);
                int start = line.Offset + Math.Min(match.Column, line.Length);
                int length = Math.Min(match.Length, line.EndOffset - start);
                BackgroundGeometryBuilder builder = new() { CornerRadius = 2 };
                builder.AddSegment(textView, new TextSegment { StartOffset = start, Length = length });
                if (builder.CreateGeometry() is { } geometry)
                {
                    bool isCurrent = match == owner.CurrentFindMatch;
                    drawingContext.DrawGeometry(isCurrent ? current : hit, isCurrent ? currentEdge : null, geometry);
                }
            }
        }
    }

    /// <summary>Hunk headers read as quiet structure, not code.</summary>
    private sealed class HunkHeaderColorizer(DiffEditor owner) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            if (owner.RowAt(line.LineNumber)?.Kind != DiffRowKind.HunkHeader || line.Length == 0)
            {
                return;
            }

            IBrush brush = owner.Brush("Gauge.DiffHunkFg");
            ChangeLinePart(line.Offset, line.EndOffset, element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                element.TextRunProperties.SetTypeface(new Typeface(element.TextRunProperties.Typeface.FontFamily, FontStyle.Italic));
            });
        }
    }
}
