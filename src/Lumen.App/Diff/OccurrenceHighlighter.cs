using Avalonia.Media;
using Avalonia.Threading;
using AvaloniaEdit.Document;
using AvaloniaEdit.Editing;
using AvaloniaEdit.Rendering;

namespace Lumen.App.Diff;

/// <summary>
/// Highlights the other occurrences of the selected word, or of the word at the caret after a short pause: an
/// outlined neutral box, distinct from find's amber, and a tick on the overview ruler. Ctrl+Shift+Down / Up walk
/// them (Visual Studio's next / previous highlighted reference). Text-based: whole word, case-sensitive.
/// </summary>
internal sealed class OccurrenceHighlighter : IBackgroundRenderer
{
    /// <summary>How long the caret rests on a word before its occurrences light up.</summary>
    public static readonly TimeSpan Delay = TimeSpan.FromMilliseconds(250);

    /// <summary>Past this many hits the marks stop being useful (and cost); none are drawn.</summary>
    public const int MaxOccurrences = 2000;

    private readonly DiffEditor _owner;
    private readonly TextArea _area;
    private readonly DispatcherTimer _timer;

    public OccurrenceHighlighter(DiffEditor owner, TextArea area)
    {
        _owner = owner;
        _area = area;
        _timer = new DispatcherTimer { Interval = Delay };
        _timer.Tick += (_, _) =>
        {
            _timer.Stop();
            Update();
        };
        area.Caret.PositionChanged += (_, _) => Schedule();
        area.SelectionChanged += (_, _) => Schedule();
    }

    public KnownLayer Layer => KnownLayer.Selection;

    /// <summary>The word being highlighted, or null.</summary>
    public string? Word { get; private set; }

    public IReadOnlyList<FindMatch> Occurrences { get; private set; } = [];

    public event EventHandler? Changed;

    public void Clear()
    {
        _timer.Stop();
        Set(null, []);
    }

    private void Schedule()
    {
        _timer.Stop();

        // A selection is a deliberate choice: show it at once. A caret move waits for the reader to settle.
        if (!_area.Selection.IsEmpty)
        {
            Update();
            return;
        }

        _timer.Start();
    }

    /// <summary>Finds the word under the caret (or the selected word) and every whole-word occurrence of it.</summary>
    public void Update()
    {
        if (_owner.Diff is not { } diff || _area.Document is not { } document || document.TextLength == 0)
        {
            Set(null, []);
            return;
        }

        string? word = WordAtCaret(document);
        if (word is null || word.Length < 2)
        {
            Set(null, []);
            return;
        }

        if (word == Word)
        {
            return;
        }

        Set(word, Find(diff, word));
    }

    private string? WordAtCaret(TextDocument document)
    {
        if (!_area.Selection.IsEmpty)
        {
            string selected = _area.Selection.GetText();
            return selected.Length > 0 && selected.All(WordDiff.IsWordChar) ? selected : null;
        }

        int offset = Math.Clamp(_area.Caret.Offset, 0, document.TextLength);
        DocumentLine line = document.GetLineByOffset(offset);
        if (_owner.Diff?.RowAt(line.LineNumber)?.Kind is DiffRowKind.Card or DiffRowKind.HunkHeader or DiffRowKind.Filler)
        {
            return null;
        }

        int start = offset;
        while (start > line.Offset && WordDiff.IsWordChar(document.GetCharAt(start - 1)))
        {
            start--;
        }

        int end = offset;
        while (end < line.EndOffset && WordDiff.IsWordChar(document.GetCharAt(end)))
        {
            end++;
        }

        return end > start ? document.GetText(start, end - start) : null;
    }

    /// <summary>Every whole-word, case-sensitive occurrence of <paramref name="word"/> in code rows.</summary>
    public static IReadOnlyList<FindMatch> Find(DiffDocument diff, string word)
    {
        List<FindMatch> matches = new List<FindMatch>();
        string[] lines = diff.Text.Split('\n');
        for (int i = 0; i < lines.Length; i++)
        {
            if (diff.RowAt(i + 1)?.Kind is DiffRowKind.Card or DiffRowKind.HunkHeader or DiffRowKind.Filler)
            {
                continue;
            }

            string text = lines[i];
            for (int at = text.IndexOf(word, StringComparison.Ordinal); at >= 0; at = text.IndexOf(word, at + word.Length, StringComparison.Ordinal))
            {
                bool before = at > 0 && WordDiff.IsWordChar(text[at - 1]);
                bool after = at + word.Length < text.Length && WordDiff.IsWordChar(text[at + word.Length]);
                if (!before && !after)
                {
                    matches.Add(new FindMatch(i + 1, at, word.Length));
                    if (matches.Count > MaxOccurrences)
                    {
                        return [];
                    }
                }
            }
        }

        return matches;
    }

    private void Set(string? word, IReadOnlyList<FindMatch> occurrences)
    {
        if (word is null && Word is null)
        {
            return;
        }

        Word = word;
        Occurrences = occurrences;
        _owner.TextView.InvalidateLayer(Layer);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void Draw(TextView textView, DrawingContext drawingContext)
    {
        if (Occurrences.Count == 0 || textView.Document is not { } document || !textView.VisualLinesValid)
        {
            return;
        }

        int first = textView.VisualLines[0].FirstDocumentLine.LineNumber;
        int last = textView.VisualLines[^1].LastDocumentLine.LineNumber;
        IBrush fill = _owner.Brush("Code.Occurrence");
        Pen edge = new Pen(_owner.Brush("Code.Occurrence.Edge"), 1);
        foreach (FindMatch match in Occurrences)
        {
            if (match.DocumentLine < first || match.DocumentLine > last || match.DocumentLine > document.LineCount)
            {
                continue;
            }

            DocumentLine line = document.GetLineByNumber(match.DocumentLine);
            int start = line.Offset + Math.Min(match.Column, line.Length);
            BackgroundGeometryBuilder builder = new BackgroundGeometryBuilder { CornerRadius = 2, AlignToWholePixels = true, BorderThickness = 1 };
            builder.AddSegment(textView, new TextSegment { StartOffset = start, Length = Math.Min(match.Length, line.EndOffset - start) });
            if (builder.CreateGeometry() is { } geometry)
            {
                drawingContext.DrawGeometry(fill, edge, geometry);
            }
        }
    }
}
