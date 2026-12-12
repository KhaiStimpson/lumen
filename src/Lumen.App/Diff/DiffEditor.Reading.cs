using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using AvaloniaEdit;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;
using Lumen.App.Diff.Outline;
using Lumen.App.Motion;

namespace Lumen.App.Diff;

/// <summary>
/// Reading comfort: zoom, tab stops, word wrap, go to line, occurrence highlights, and in
/// the full-file view outlining and the sticky scope header. Kept apart from the diff drawing in DiffEditor.cs.
/// </summary>
public sealed partial class DiffEditor
{
    /// <summary>Wrap long lines instead of scrolling sideways (unified view; the split view keeps rows unwrapped).</summary>
    public static readonly StyledProperty<bool> WordWrapProperty =
        AvaloniaProperty.Register<DiffEditor, bool>(nameof(WordWrap));

    /// <summary>Outlining (code folding) in the full-file view. Off for split sides, whose rows must stay paired.</summary>
    public static readonly StyledProperty<bool> AllowOutliningProperty =
        AvaloniaProperty.Register<DiffEditor, bool>(nameof(AllowOutlining), true);

    /// <summary>The sticky header naming the enclosing type and member (full-file view, head side).</summary>
    public static readonly StyledProperty<bool> ShowStickyScopeProperty =
        AvaloniaProperty.Register<DiffEditor, bool>(nameof(ShowStickyScope), true);

    /// <summary>A jumped-to line shows at once, holds, then fades out over motion-slow with ease-exit.</summary>
    private static readonly TimeSpan FlashDuration = Services.Timings.FlashHold + GaugeMotion.Slow;

    private OccurrenceHighlighter _occurrences = null!;
    private OutlineFolding _outlining = null!;
    private StickyScopeHeader _sticky = null!;
    private int _structureVersion;
    private IReadOnlyList<int> _structureLines = [];
    private (int Line, DateTime Until)? _flash;

    public bool WordWrap
    {
        get => GetValue(WordWrapProperty);
        set => SetValue(WordWrapProperty, value);
    }

    public bool AllowOutlining
    {
        get => GetValue(AllowOutliningProperty);
        set => SetValue(AllowOutliningProperty, value);
    }

    public bool ShowStickyScope
    {
        get => GetValue(ShowStickyScopeProperty);
        set => SetValue(ShowStickyScopeProperty, value);
    }

    /// <summary>
    /// Where fold ranges and scopes come from. The brace/indentation reader by default; the engine's symbol service
    /// plugs in here once it serves outlines (see <see cref="ICodeStructureProvider"/>).
    /// </summary>
    public ICodeStructureProvider StructureProvider { get; set; } = BraceStructureProvider.Instance;

    /// <summary>The shown file's structure (empty outside the full-file view).</summary>
    public CodeStructure Structure { get; private set; } = CodeStructure.Empty;

    /// <summary>Raised when <see cref="Structure"/> has been read for the current document.</summary>
    public event EventHandler? StructureChanged;

    /// <summary>Occurrences of the word at the caret, for the ruler and tests.</summary>
    public IReadOnlyList<FindMatch> Occurrences => _occurrences.Occurrences;

    public string? OccurrenceWord => _occurrences.Word;

    internal OutlineFolding Outlining => _outlining;

    /// <summary>The sticky header's scopes, outermost first (empty when it is hidden).</summary>
    public IReadOnlyList<StructureRange> StickyScopes => _sticky.Shown;

    /// <summary>The line flashed by go to line, while it is lit.</summary>
    internal int? FlashLine => _flash is { } f && App.Time.GetUtcNow().UtcDateTime < f.Until ? f.Line : null;

    /// <summary>The editor's own text area, for tests and the navigation work that follows (caret, selection).</summary>
    internal TextEditor TextEditor => _editor;

    private void InitialiseReading(Panel codeHost)
    {
        TextArea area = _editor.TextArea;
        _occurrences = new OccurrenceHighlighter(this, area);
        // Word marks paint over the row backgrounds; occurrences sit under find's matches.
        IList<IBackgroundRenderer> renderers = area.TextView.BackgroundRenderers;
        renderers.Insert(renderers.IndexOf(_background) + 1, new WordDiffRenderer(this));
        renderers.Insert(renderers.IndexOf(_background) + 2, _occurrences);
        _occurrences.Changed += (_, _) => _ruler.InvalidateVisual();
        _outlining = new OutlineFolding(this, area);
        _sticky = new StickyScopeHeader(this);
        codeHost.Children.Add(_sticky);

        _editor.Options.IndentationSize = CodeAreaSettings.Current.TabSize;
        _editor.Options.ShowTabs = false;

        // Ctrl+wheel zooms, as in Visual Studio; tunnel so the scroll viewer doesn't scroll first.
        _editor.AddHandler(PointerWheelChangedEvent, OnZoomWheel, RoutingStrategies.Tunnel, handledEventsToo: true);
        _editor.PropertyChanged += (_, e) =>
        {
            if (e.Property == TextEditor.FontSizeProperty)
            {
                // AvaloniaEdit keeps its default line height (used for every line not yet laid out, so for scrolling and
                // the ruler's map) until an option changes; nudge one so it re-measures at the new size.
                double factor = _editor.Options.LineHeightFactor;
                _editor.Options.LineHeightFactor = factor + 0.001;
                _editor.Options.LineHeightFactor = factor;

                // Digit widths change with the font: the gutter re-measures; the ruler maps the new heights.
                _gutter.InvalidateMeasure();
                _ruler.InvalidateVisual();
            }
        };
        area.TextView.ScrollOffsetChanged += (_, _) => UpdateStickyScope();
        area.TextView.VisualLinesChanged += (_, _) => UpdateStickyScope();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        CodeAreaSettings.Current.PropertyChanged += OnCodeAreaSettingsChanged;
        _editor.Options.IndentationSize = CodeAreaSettings.Current.TabSize;
        AttachSymbolKeys(TopLevel.GetTopLevel(this));
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachSymbolKeys();
        CodeAreaSettings.Current.PropertyChanged -= OnCodeAreaSettingsChanged;
    }

    private void OnCodeAreaSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CodeAreaSettings.TabSize))
        {
            _editor.Options.IndentationSize = CodeAreaSettings.Current.TabSize;
        }
    }

    private void OnZoomWheel(object? sender, PointerWheelEventArgs e)
    {
        if (!e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.Delta.Y == 0)
        {
            return;
        }

        if (e.Delta.Y > 0)
        {
            CodeAreaSettings.Current.ZoomIn();
        }
        else
        {
            CodeAreaSettings.Current.ZoomOut();
        }

        e.Handled = true;
    }

    /// <summary>Before the document is replaced: outlining and highlights belong to the old one.</summary>
    private void OnDocumentReplacing()
    {
        _structureVersion++;
        _outlining.Detach();
        _occurrences.Clear();
        _flash = null;
        Structure = CodeStructure.Empty;
        _structureLines = [];
        _sticky.Show([], _ => null);
    }

    private void OnDocumentReplaced()
    {
        _editor.WordWrap = WordWrap;
        _ = LoadStructureAsync();
    }

    private void OnReadingPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        if (change.Property == WordWrapProperty)
        {
            _editor.WordWrap = WordWrap;
            if (WordWrap)
            {
                _editor.ScrollToHorizontalOffset(0);
            }

            _ruler.InvalidateVisual();
        }
        else if (change.Property == AllowOutliningProperty || change.Property == ShowStickyScopeProperty)
        {
            _ = LoadStructureAsync();
        }
    }

    /// <summary>Reads the full file's structure (off the UI thread only if the provider is asynchronous) and applies it.</summary>
    private async Task LoadStructureAsync()
    {
        int version = ++_structureVersion;
        DiffDocument? diff = Diff;
        if (diff is not { IsFullFile: true, IsEmpty: false } || (!AllowOutlining && !ShowStickyScope))
        {
            _outlining.Detach();
            Structure = CodeStructure.Empty;
            _sticky.Show([], _ => null);
            StructureChanged?.Invoke(this, EventArgs.Empty);
            return;
        }

        (string text, IReadOnlyList<int> lines) = diff.HeadText();
        CodeStructure structure = await StructureProvider.GetStructureAsync(diff.Path, LineSide.Right, text, CancellationToken.None).ConfigureAwait(true);
        if (version != _structureVersion || !ReferenceEquals(diff, Diff))
        {
            return;
        }

        Structure = structure;
        _structureLines = lines;
        if (AllowOutlining)
        {
            _outlining.Apply(structure, lines);
        }
        else
        {
            _outlining.Detach();
        }

        UpdateStickyScope();
        StructureChanged?.Invoke(this, EventArgs.Empty);
    }

    private int? DocumentLineOfFileLine(int fileLine) =>
        fileLine >= 1 && fileLine <= _structureLines.Count ? _structureLines[fileLine - 1] : null;

    /// <summary>The scopes enclosing the first line on screen whose own first line has scrolled above it.</summary>
    private void UpdateStickyScope()
    {
        if (!ShowStickyScope || Structure.Ranges.Count == 0 || Diff is not { } diff || !TextView.VisualLinesValid)
        {
            _sticky.Show([], _ => null);
            return;
        }

        // The line just under the header decides; find the first head line at or after it.
        double probe = TextView.VerticalOffset + (_sticky.IsVisible ? _sticky.Bounds.Height : 0) + 1;
        int top = TextView.GetDocumentLineByVisualTop(probe)?.LineNumber ?? 1;
        int headLine = 0;
        for (int line = top; line <= diff.Rows.Count && headLine == 0; line++)
        {
            headLine = diff.Rows[line - 1] is { NewNumber: > 0, Kind: not DiffRowKind.Card } row ? row.NewNumber : 0;
        }

        List<StructureRange> scopes = headLine == 0 ? [] : Structure.EnclosingScopes(headLine)
            .Where(s => DocumentLineOfFileLine(s.StartLine) is { } start && start < top)
            .ToList();
        _sticky.Show(scopes, s => DocumentLineOfFileLine(s.StartLine));
    }

    /// <summary>Ctrl+M, M / Ctrl+M, L / Ctrl+M, O. False when there is nothing to outline (not the full-file view).</summary>
    public bool ToggleOutliningAtCaret() => _outlining.ToggleAtCaret();

    public bool ToggleAllOutlining() => _outlining.ToggleAll();

    public bool CollapseToDefinitions() => _outlining.CollapseToDefinitions();

    /// <summary>
    /// Go to line: opens any folded range around it, puts the caret on it, lights it briefly and springs it into view.
    /// </summary>
    public Task GoToDocumentLineAsync(int documentLine, IMotionService? motion)
    {
        if (Diff is null || documentLine < 1 || documentLine > _editor.Document.LineCount)
        {
            return Task.CompletedTask;
        }

        _outlining.Unfold(documentLine);
        _editor.TextArea.Caret.Line = documentLine;
        _editor.TextArea.Caret.Column = 1;
        _editor.TextArea.ClearSelection();
        _flash = (documentLine, App.Time.GetUtcNow().UtcDateTime + FlashDuration);
        TextView.InvalidateLayer(KnownLayer.Background);
        Avalonia.Threading.DispatcherTimer.RunOnce(() => TextView.InvalidateLayer(KnownLayer.Background), Services.Timings.FlashHold);
        return RevealDocumentLineAsync(documentLine, motion);
    }

    /// <summary>Ctrl+Shift+Down / Up: the caret moves to the next or previous occurrence of the highlighted word.</summary>
    public bool StepOccurrence(int direction)
    {
        _occurrences.Update();
        if (_occurrences.Occurrences is not { Count: > 1 } occurrences)
        {
            return false;
        }

        Caret caret = _editor.TextArea.Caret;
        (int Line, int Column) here = (caret.Line, Column: caret.Column - 1);
        int index = occurrences.ToList().FindIndex(m => m.DocumentLine == here.Line && here.Column >= m.Column && here.Column <= m.Column + m.Length);
        if (index < 0)
        {
            index = direction > 0
                ? occurrences.ToList().FindIndex(m => (m.DocumentLine, m.Column).CompareTo(here) > 0) - 1
                : occurrences.ToList().FindLastIndex(m => (m.DocumentLine, m.Column).CompareTo(here) < 0) + 1;
        }

        FindMatch next = occurrences[((index + direction) % occurrences.Count + occurrences.Count) % occurrences.Count];
        _outlining.Unfold(next.DocumentLine);
        caret.Line = next.DocumentLine;
        caret.Column = next.Column + 1;
        _ = RevealDocumentLineAsync(next.DocumentLine, App.Motion);
        return true;
    }

    /// <summary>Selected text on one line (find's pre-fill), or null.</summary>
    public string? SelectedText
    {
        get
        {
            Selection selection = _editor.TextArea.Selection;
            if (selection.IsEmpty)
            {
                return null;
            }

            string text = selection.GetText();
            return text.Length is > 0 and <= 200 && !text.Contains('\n', StringComparison.Ordinal) && !text.Contains(DiffDocument.CardPlaceholder, StringComparison.Ordinal)
                ? text
                : null;
        }
    }

    /// <summary>The flashed go-to-line row, drawn under everything else on the background layer.</summary>
    private void DrawFlash(TextView textView, DrawingContext drawingContext)
    {
        if (FlashLine is not { } line || _flash is not { } flash)
        {
            return;
        }

        // The fade: the last motion-slow of the flash, eased out; under reduced motion it simply ends.
        TimeSpan left = flash.Until - App.Time.GetUtcNow().UtcDateTime;
        bool fading = left < GaugeMotion.Slow && !App.Motion.ReducedMotion;
        double opacity = fading ? 1 - GaugeMotion.EaseExit.Ease(1 - (left / GaugeMotion.Slow)) : 1;
        if (fading)
        {
            Avalonia.Threading.DispatcherTimer.RunOnce(() => textView.InvalidateLayer(KnownLayer.Background), Services.Timings.FrameInterval);
        }

        using DrawingContext.PushedState faded = drawingContext.PushOpacity(opacity);
        foreach (VisualLine visual in textView.VisualLines)
        {
            if (visual.FirstDocumentLine.LineNumber == line)
            {
                double y = visual.VisualTop - textView.VerticalOffset;
                double width = textView.Bounds.Width + textView.HorizontalOffset + 24;
                drawingContext.FillRectangle(Brush("Gauge.DiffFocus"), new Rect(-textView.HorizontalOffset - 12, y, width, visual.Height));
                // The view clips at its left edge, so the accent edge sits just inside it.
                drawingContext.FillRectangle(Brush("Gauge.Accent"), new Rect(0, y, 2, visual.Height));
            }
        }
    }
}
