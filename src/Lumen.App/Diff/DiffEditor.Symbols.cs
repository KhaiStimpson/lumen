using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Lumen.App.Diff.Outline;
using Lumen.App.Diff.Symbols;
using Lumen.App.Motion;
using Lumen.Contracts;

namespace Lumen.App.Diff;

/// <summary>A pointer or caret on code that has symbols: where, the navigable name there (if any) and its box on screen.</summary>
/// <param name="Anchor">The name's (or token's) box, relative to the editor that raised the event.</param>
public sealed record SymbolPointer(string Path, FilePosition Position, NavigableSpan? Span, Rect Anchor);

/// <summary>Right-click or the Menu key on code: where (null off the code) and the point to open the menu at.</summary>
public sealed record CodeMenuRequest(string Path, FilePosition? Position, Point At);

/// <summary>
/// Symbols in the editor: semantic colours, the Ctrl-hover link, Ctrl+click, the resting
/// hover and the code menu. The editor only reports where things happen; the view model decides what they mean.
/// </summary>
public sealed partial class DiffEditor
{
    /// <summary>The engine's answers for the shown file (ignored when its path isn't the document's).</summary>
    public static readonly StyledProperty<CodeSymbols> SymbolsProperty =
        AvaloniaProperty.Register<DiffEditor, CodeSymbols>(nameof(Symbols), CodeSymbols.None);

    /// <summary>How long the pointer rests on a name before its hover card is asked for.</summary>
    public static readonly TimeSpan HoverDelay = TimeSpan.FromMilliseconds(450);

    private DispatcherTimer _hoverTimer = null!;
    private (int DocumentLine, int Column, int Length)? _link;
    private SymbolPointer? _hoverCandidate;
    private bool _hoverShown;
    private Point? _pointer;
    private Cursor? _textCursor;
    private TopLevel? _keyRoot;

    public CodeSymbols Symbols
    {
        get => GetValue(SymbolsProperty);
        set => SetValue(SymbolsProperty, value);
    }

    /// <summary>Ctrl+click on a name (or on any code: the view model asks the engine).</summary>
    public event EventHandler<SymbolPointer>? SymbolNavigateRequested;

    /// <summary>The pointer rested on a name.</summary>
    public event EventHandler<SymbolPointer>? SymbolHoverRequested;

    /// <summary>The hover should go: the pointer moved off, left, the view scrolled or the document changed.</summary>
    public event EventHandler? SymbolHoverEnded;

    /// <summary>Right-click on the code.</summary>
    public event EventHandler<CodeMenuRequest>? CodeMenuRequested;

    /// <summary>The Ctrl-hover link shown now: document line, column and length (tests and capture).</summary>
    internal (int DocumentLine, int Column, int Length)? LinkSpan => _link;

    /// <summary>The file position under the pointer when it was last over code, or null.</summary>
    public FilePosition? LastPointerPosition { get; private set; }

    private void InitialiseSymbols()
    {
        TextView view = _editor.TextArea.TextView;
        view.LineTransformers.Add(new SemanticColorizer(this));
        view.LineTransformers.Add(new LinkColorizer(this));
        StructureProvider = new SymbolStructureProvider(() => Symbols, BraceStructureProvider.Instance);

        _hoverTimer = new DispatcherTimer { Interval = HoverDelay };
        _hoverTimer.Tick += (_, _) =>
        {
            _hoverTimer.Stop();
            if (_hoverCandidate is { } candidate)
            {
                _hoverShown = true;
                SymbolHoverRequested?.Invoke(this, candidate);
            }
        };

        _textCursor = _editor.TextArea.Cursor;
        view.AddHandler(PointerMovedEvent, OnCodePointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        view.PointerExited += (_, _) => OnCodePointerLeft();
        _editor.TextArea.AddHandler(PointerPressedEvent, OnCodePointerPressed, RoutingStrategies.Tunnel);
        view.ScrollOffsetChanged += (_, _) => EndHover();
    }

    private void OnSymbolsPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property != SymbolsProperty)
        {
            return;
        }

        CodeSymbols? old = change.OldValue as CodeSymbols;
        CodeSymbols now = Symbols;
        SetLink(null);
        TextView.Redraw();

        // Exact structure (collapse, the sticky header) once the head side's outline arrives for this file.
        if (Diff is { } diff && now.Path == diff.Path && now.IsReady(LineSide.Right) && (old is null || old.Path != now.Path || !old.IsReady(LineSide.Right)))
        {
            _ = LoadStructureAsync();
        }
    }

    private void AttachSymbolKeys(TopLevel? root)
    {
        DetachSymbolKeys();
        _keyRoot = root;
        if (root is not null)
        {
            root.AddHandler(KeyDownEvent, OnRootModifierKey, RoutingStrategies.Tunnel, handledEventsToo: true);
            root.AddHandler(KeyUpEvent, OnRootModifierKey, RoutingStrategies.Tunnel, handledEventsToo: true);
        }
    }

    private void DetachSymbolKeys()
    {
        if (_keyRoot is not null)
        {
            _keyRoot.RemoveHandler(KeyDownEvent, OnRootModifierKey);
            _keyRoot.RemoveHandler(KeyUpEvent, OnRootModifierKey);
            _keyRoot = null;
        }
    }

    /// <summary>Pressing or letting go of Ctrl over a name shows or hides its link without moving the pointer.</summary>
    private void OnRootModifierKey(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.LeftCtrl or Key.RightCtrl && _pointer is { } point)
        {
            UpdateLink(point, e.KeyModifiers.HasFlag(KeyModifiers.Control) && e.RoutedEvent == KeyDownEvent);
        }
        else if (e.Key == Key.Escape)
        {
            EndHover();
        }
    }

    private void OnCodePointerMoved(object? sender, PointerEventArgs e)
    {
        Point point = e.GetPosition(this);
        _pointer = point;
        bool ctrl = e.KeyModifiers.HasFlag(KeyModifiers.Control);
        UpdateLink(point, ctrl);
        if (ctrl || e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            EndHover();
            return;
        }

        SymbolPointer? hit = PointerAt(point, forHover: true);
        if (hit is null)
        {
            EndHover();
            return;
        }

        // Still on the same name: leave the card (or the countdown) alone.
        if (_hoverCandidate is { } current && current.Position.Side == hit.Position.Side && current.Position.Line == hit.Position.Line
            && current.Anchor == hit.Anchor)
        {
            return;
        }

        EndHover();
        _hoverCandidate = hit;
        _hoverTimer.Start();
    }

    private void OnCodePointerLeft()
    {
        _pointer = null;
        SetLink(null);
        EndHover();
    }

    private void OnCodePointerPressed(object? sender, PointerPressedEventArgs e)
    {
        Point point = e.GetPosition(this);
        PointerPointProperties properties = e.GetCurrentPoint(this).Properties;
        EndHover();
        if (properties.IsLeftButtonPressed && e.KeyModifiers.HasFlag(KeyModifiers.Control) && PointerAt(point, forHover: false) is { } hit)
        {
            SymbolNavigateRequested?.Invoke(this, hit);
            e.Handled = true;
            return;
        }

        if (properties.IsRightButtonPressed && Diff is { } diff)
        {
            // Visual Studio moves the caret to a right-click outside the selection, so the menu acts on what was clicked.
            DocumentPosition? position = DocumentPositionAt(point);
            if (position is { } p && !SelectionContains(p))
            {
                _editor.TextArea.Caret.Line = p.Line;
                _editor.TextArea.Caret.Column = p.Column + 1;
                _editor.TextArea.ClearSelection();
            }

            CodeMenuRequested?.Invoke(this, new CodeMenuRequest(diff.Path, position is { } q ? ToFilePosition(q) : null, point));
            e.Handled = true;
        }
    }

    private bool SelectionContains(DocumentPosition position)
    {
        Selection selection = _editor.TextArea.Selection;
        if (selection.IsEmpty || _editor.Document is not { } document || position.Line > document.LineCount)
        {
            return false;
        }

        int offset = document.GetLineByNumber(position.Line).Offset + position.Column;
        return selection.Segments.Any(s => offset >= s.StartOffset && offset <= s.EndOffset);
    }

    /// <summary>The name (Ctrl) or token (hover) under a point, with its box.</summary>
    private SymbolPointer? PointerAt(Point point, bool forHover)
    {
        if (Diff is not { } diff || DocumentPositionAt(point) is not { } position || ToFilePosition(position) is not { } file)
        {
            LastPointerPosition = null;
            return null;
        }

        LastPointerPosition = file;
        CodeSymbols symbols = Symbols.Path == diff.Path ? Symbols : CodeSymbols.None;
        NavigableSpan? span = symbols.NavigableAt(file);
        if (span is not null)
        {
            return new SymbolPointer(diff.Path, file, span, TokenRect(position.Line, span.Column, span.Length));
        }

        // A resting pointer only asks about something that has a token there (not whitespace or the space after a line).
        if (forHover && symbols.TokenAt(file) is { } token && SyntaxToken.For(token.Classification) is not (SyntaxToken.Punctuation or SyntaxToken.Comment or SyntaxToken.Literal or null))
        {
            return new SymbolPointer(diff.Path, file, null, TokenRect(position.Line, token.Column, token.Length));
        }

        return forHover ? null : new SymbolPointer(diff.Path, file, null, TokenRect(position.Line, file.Column, 1));
    }

    private void UpdateLink(Point point, bool ctrl)
    {
        if (!ctrl || PointerAt(point, forHover: false) is not { Span: { } span } || DocumentPositionAt(point) is not { } position)
        {
            SetLink(null);
            return;
        }

        SetLink((position.Line, span.Column, span.Length));
    }

    private void SetLink((int DocumentLine, int Column, int Length)? link)
    {
        if (_link == link)
        {
            return;
        }

        (int DocumentLine, int Column, int Length)? old = _link;
        _link = link;
        _editor.TextArea.Cursor = link is null ? _textCursor : new Cursor(StandardCursorType.Hand);
        RedrawDocumentLine(old?.DocumentLine);
        RedrawDocumentLine(link?.DocumentLine);
    }

    private void RedrawDocumentLine(int? documentLine)
    {
        if (documentLine is { } line && _editor.Document is { } document && line >= 1 && line <= document.LineCount)
        {
            TextView.Redraw(document.GetLineByNumber(line));
        }
    }

    /// <summary>Hides the hover card (or stops it from appearing).</summary>
    public void EndHover()
    {
        _hoverTimer?.Stop();
        _hoverCandidate = null;
        if (_hoverShown)
        {
            _hoverShown = false;
            SymbolHoverEnded?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Shows the Ctrl-hover link on the name at a file position, as if Ctrl were held over it (capture, tests).</summary>
    public bool ShowLinkAt(FilePosition position)
    {
        if (ToDocumentPosition(position) is not { } at || Symbols.NavigableAt(position) is not { } span)
        {
            return false;
        }

        SetLink((at.Line, span.Column, span.Length));
        return true;
    }

    /// <summary>The name or token at a file position with its box, as the pointer would find it (keys, capture, tests).</summary>
    public SymbolPointer? SymbolAt(FilePosition position, bool inclusiveEnd = true)
    {
        if (Diff is not { } diff || ToDocumentPosition(position) is not { } at)
        {
            return null;
        }

        CodeSymbols symbols = Symbols.Path == diff.Path ? Symbols : CodeSymbols.None;
        NavigableSpan? span = symbols.NavigableAt(position, inclusiveEnd);
        ClassifiedSpan? token = span is null ? symbols.TokenAt(position) : null;
        int column = span?.Column ?? token?.Column ?? position.Column;
        int length = span?.Length ?? token?.Length ?? 1;
        return new SymbolPointer(diff.Path, position, span, TokenRect(at.Line, column, length));
    }

    /// <summary>The first document line at the top of the view.</summary>
    public int TopDocumentLine
    {
        get
        {
            TextView.EnsureVisualLines();
            return TextView.GetDocumentLineByVisualTop(_editor.VerticalOffset)?.LineNumber ?? 1;
        }
    }

    /// <summary>The caret's line is on screen.</summary>
    public bool IsCaretOnScreen
    {
        get
        {
            double top = TextView.GetVisualTopByDocumentLine(Math.Max(1, CaretPosition.Line));
            return top >= _editor.VerticalOffset - 1 && top <= _editor.VerticalOffset + TextView.Bounds.Height;
        }
    }

    /// <summary>The caret's file position (null on a card, hunk header or filler).</summary>
    public FilePosition? CaretFilePosition => ToFilePosition(CaretPosition);

    /// <summary>A box around columns of a document line, relative to this editor (for cards and menus to stand by).</summary>
    public Rect TokenRect(int documentLine, int column, int length)
    {
        TextView view = TextView;
        if (_editor.Document is not { } document || documentLine < 1 || documentLine > document.LineCount)
        {
            return default;
        }

        view.EnsureVisualLines();
        DocumentLine line = document.GetLineByNumber(documentLine);
        VisualLine visual = view.GetOrConstructVisualLine(line);
        Point start = visual.GetVisualPosition(visual.GetVisualColumn(Math.Min(column, line.Length)), VisualYPosition.LineTop);
        Point end = visual.GetVisualPosition(visual.GetVisualColumn(Math.Min(column + length, line.Length)), VisualYPosition.LineBottom);
        Point topLeft = new Point(start.X, start.Y) - view.ScrollOffset;
        Point bottomRight = new Point(Math.Max(end.X, start.X + 4), end.Y) - view.ScrollOffset;
        return view.TranslatePoint(topLeft, this) is { } a && view.TranslatePoint(bottomRight, this) is { } b ? new Rect(a, b) : default;
    }

    /// <summary>
    /// Lands on a name: opens any collapsed range around it, puts the caret at its start (its other uses light up as the
    /// word at the caret), lights the line briefly and springs it into view. Not selected: a selection would repaint the
    /// name in the selection colour and hide its own.
    /// </summary>
    public Task RevealSymbolAsync(int documentLine, int column, int length, IMotionService? motion)
    {
        if (_editor.Document is not { } document || documentLine < 1 || documentLine > document.LineCount)
        {
            return Task.CompletedTask;
        }

        _outlining.Unfold(documentLine);
        DocumentLine line = document.GetLineByNumber(documentLine);
        int start = Math.Min(column, line.Length);
        TextArea area = _editor.TextArea;
        area.Caret.Line = documentLine;
        area.Caret.Column = start + 1;
        area.ClearSelection();

        Flash(documentLine);
        return RevealDocumentLineAsync(documentLine, motion);
    }

    /// <summary>Restores an exact scroll position (going back lands where the reader was).</summary>
    public void RestoreScroll(double offset, DocumentPosition? caret)
    {
        TextView.EnsureVisualLines();
        if (caret is { } c && _editor.Document is { } document && c.Line >= 1 && c.Line <= document.LineCount)
        {
            _outlining.Unfold(c.Line);
            _editor.TextArea.Caret.Line = c.Line;
            _editor.TextArea.Caret.Column = c.Column + 1;
        }

        SetVerticalOffset(offset);
    }

    /// <summary>Puts the caret at a document position (tests, capture, the context menu).</summary>
    public void PlaceCaret(DocumentPosition position)
    {
        _editor.TextArea.Caret.Line = position.Line;
        _editor.TextArea.Caret.Column = position.Column + 1;
        _editor.TextArea.ClearSelection();
    }

    /// <summary>Copies the selection (or the caret's line, as Visual Studio does with nothing selected).</summary>
    public async Task CopyAsync()
    {
        TextArea area = _editor.TextArea;
        string text = area.Selection.IsEmpty
            ? (_editor.Document is { } document && CaretPosition.Line <= document.LineCount ? document.GetText(document.GetLineByNumber(CaretPosition.Line)) + Environment.NewLine : "")
            : area.Selection.GetText();
        text = text.Replace(DiffDocument.CardPlaceholder.ToString(), "", StringComparison.Ordinal);
        if (text.Length > 0 && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
        {
            await Avalonia.Input.Platform.ClipboardExtensions.SetTextAsync(clipboard, text).ConfigureAwait(true);
        }
    }

    private void Flash(int documentLine)
    {
        _flash = (documentLine, App.Time.GetUtcNow().UtcDateTime + FlashDuration);
        TextView.InvalidateLayer(KnownLayer.Background);
        DispatcherTimer.RunOnce(() => TextView.InvalidateLayer(KnownLayer.Background), FlashDuration + TimeSpan.FromMilliseconds(50));
    }

    /// <summary>The Ctrl-hover link: the name in the accent colour, underlined.</summary>
    private sealed class LinkColorizer(DiffEditor owner) : DocumentColorizingTransformer
    {
        protected override void ColorizeLine(DocumentLine line)
        {
            if (owner._link is not { } link || link.DocumentLine != line.LineNumber || link.Column >= line.Length)
            {
                return;
            }

            IBrush brush = owner.Brush("Accent");
            int start = line.Offset + link.Column;
            ChangeLinePart(start, Math.Min(line.EndOffset, start + link.Length), element =>
            {
                element.TextRunProperties.SetForegroundBrush(brush);
                element.TextRunProperties.SetTextDecorations(TextDecorations.Underline);
            });
        }
    }
}
