using System.Text;
using Lumen.Contracts;

namespace Lumen.App.Diff;

public enum DiffRowKind
{
    HunkHeader,
    Context,
    Added,
    Removed,

    /// <summary>A one-character placeholder line that hosts an inline review card.</summary>
    Card,

    /// <summary>Split view: the other side has a line here and this side doesn't.</summary>
    Filler,
}

/// <param name="IsOutsideDiff">Full file view: an unchanged line between hunks. GitHub can't attach comments there.</param>
public sealed record DiffRow(DiffRowKind Kind, int OldNumber, int NewNumber, string? CardId = null, bool IsOutsideDiff = false);

/// <summary>Which side of the diff a line number refers to. Right is the head; Left is the base (deleted lines).</summary>
public enum LineSide
{
    Right,
    Left,
}

/// <summary>
/// Something shown under a line: a review card, a thread, a comment draft. Line 0 puts it at the top of the file
/// (e.g. outdated threads whose line no longer exists). <see cref="Before"/> puts it above a head line instead (a member
/// lens above its declaration).
/// </summary>
public sealed record CardAnchor(string Id, LineSide Side, int Line)
{
    /// <summary>Above the head line rather than under it.</summary>
    public bool Before { get; init; }
}

/// <summary>A find-in-file hit: document line (1-based), column and length.</summary>
public sealed record FindMatch(int DocumentLine, int Column, int Length);

/// <summary>
/// A run of changed rows (document lines <see cref="StartLine"/>..<see cref="EndLine"/>, 1-based). Cards inside the run
/// don't split it. <see cref="Fillers"/> counts split-view rows where the other side has the line.
/// </summary>
public sealed record DiffChange(int StartLine, int EndLine, int Added, int Removed, int Fillers);

/// <summary>A diff laid out side by side; the maps take a unified document line to each side's line.</summary>
public sealed record SplitDocument(DiffDocument Left, DiffDocument Right, IReadOnlyList<int> LeftLines, IReadOnlyList<int> RightLines);

/// <summary>
/// Changed lines proven mechanical, shown as one inline badge (hosted like a review card, id <c>fold:{Id}</c>). When
/// collapsed the lines are left out; when expanded they follow the badge. Old/new spans are 0 when a side has none.
/// </summary>
public sealed record DiffFold(string Id, int OldStart, int OldEnd, int NewStart, int NewEnd, bool Expanded)
{
    public const string CardPrefix = "fold:";

    public string CardId => CardPrefix + Id;

    public bool Covers(DiffLine line) => line.Kind switch
    {
        DiffLineKind.Added => NewStart > 0 && line.NewNumber >= NewStart && line.NewNumber <= NewEnd,
        DiffLineKind.Removed => OldStart > 0 && line.OldNumber >= OldStart && line.OldNumber <= OldEnd,
        _ => false,
    };
}

/// <summary>
/// A unified diff flattened into editor text. Each document line maps to one <see cref="DiffRow"/>; review cards
/// get their own placeholder line directly under the code they refer to, so the editor stays virtualised.
/// </summary>
public sealed class DiffDocument
{
    public const char CardPlaceholder = '￼';

    private readonly Dictionary<int, int> _newLineToDocumentLine = [];
    private readonly Dictionary<int, int> _oldLineToDocumentLine = [];
    private readonly Dictionary<string, int> _cardLines = new(StringComparer.Ordinal);
    private IReadOnlyDictionary<int, IReadOnlyList<LineSpan>>? _wordChanges;

    private DiffDocument(string path, string text, IReadOnlyList<DiffRow> rows, bool isFullFile = false, IReadOnlyDictionary<int, IReadOnlyList<LineSpan>>? wordChanges = null)
    {
        Path = path;
        Text = text;
        Rows = rows;
        IsFullFile = isFullFile;
        _wordChanges = wordChanges;
        Changes = FindChanges(rows);
        for (int i = 0; i < rows.Count; i++)
        {
            if (rows[i].NewNumber > 0)
            {
                _newLineToDocumentLine.TryAdd(rows[i].NewNumber, i + 1);
            }

            if (rows[i].OldNumber > 0)
            {
                _oldLineToDocumentLine.TryAdd(rows[i].OldNumber, i + 1);
            }

            if (rows[i].CardId is { } id)
            {
                _cardLines[id] = i + 1;
            }
        }
    }

    public string Path { get; }

    public string Text { get; }

    /// <summary>Rows indexed by document line - 1.</summary>
    public IReadOnlyList<DiffRow> Rows { get; }

    public int Additions => Rows.Count(r => r.Kind == DiffRowKind.Added);

    public int Deletions => Rows.Count(r => r.Kind == DiffRowKind.Removed);

    public bool IsEmpty => Rows.Count == 0;

    /// <summary>The whole head file is shown with the changes in place (full-file view): every head line has a row.</summary>
    public bool IsFullFile { get; }

    /// <summary>
    /// Word-level highlights: for a removed or added line paired with its counterpart in a replaced run, the segments
    /// that changed. Empty for any other line, and for pairs too different to mark (see <see cref="WordDiff"/>).
    /// </summary>
    public IReadOnlyList<LineSpan> WordChangesAt(int documentLine) =>
        (_wordChanges ??= FindWordChanges()).TryGetValue(documentLine, out IReadOnlyList<LineSpan>? segments) ? segments : [];

    /// <summary>
    /// The head file's text rebuilt from the rows (meaningful when <see cref="IsFullFile"/>), and the document line
    /// showing each head line (index = head line - 1). Lines the document leaves out (behind a collapsed mechanical
    /// fold badge) come back blank, mapped to the next row shown, so line numbers still match the file.
    /// </summary>
    public (string Text, IReadOnlyList<int> DocumentLines) HeadText()
    {
        int count = Rows.Where(r => r.Kind is DiffRowKind.Context or DiffRowKind.Added).Select(r => r.NewNumber).DefaultIfEmpty(0).Max();
        string[] text = new string[count];
        int[] documentLines = new int[count];
        string[] lines = Text.Split('\n');
        for (int i = 0; i < Rows.Count; i++)
        {
            if (Rows[i] is { NewNumber: > 0, Kind: DiffRowKind.Context or DiffRowKind.Added } row && documentLines[row.NewNumber - 1] == 0)
            {
                text[row.NewNumber - 1] = lines[i];
                documentLines[row.NewNumber - 1] = i + 1;
            }
        }

        for (int line = count - 1; line >= 0; line--)
        {
            if (documentLines[line] == 0)
            {
                documentLines[line] = line + 1 < count ? documentLines[line + 1] : Rows.Count;
            }
        }

        return (string.Join('\n', text.Select(t => t ?? "")), documentLines);
    }

    /// <summary>The document shows exactly this line on <paramref name="side"/> (go to line: no nearest-line fallback).</summary>
    public bool Shows(LineSide side, int line) =>
        side == LineSide.Left ? _oldLineToDocumentLine.ContainsKey(line) : _newLineToDocumentLine.ContainsKey(line);

    /// <summary>The highest line number on <paramref name="side"/> this document shows.</summary>
    public int LastLine(LineSide side) =>
        (side == LineSide.Left ? _oldLineToDocumentLine.Keys : _newLineToDocumentLine.Keys).DefaultIfEmpty(0).Max();

    /// <summary>Each run of added, removed (or, split, filler) rows, top to bottom: what the ruler and [ / ] step through.</summary>
    public IReadOnlyList<DiffChange> Changes { get; }

    public DiffRow? RowAt(int documentLine) =>
        documentLine >= 1 && documentLine <= Rows.Count ? Rows[documentLine - 1] : null;

    /// <summary>Document line showing head-side line <paramref name="newLine"/>, or the nearest one after it.</summary>
    public int? DocumentLineForNewLine(int newLine)
    {
        if (_newLineToDocumentLine.TryGetValue(newLine, out int line))
        {
            return line;
        }

        int after = _newLineToDocumentLine.Keys.Where(k => k > newLine).DefaultIfEmpty(int.MaxValue).Min();
        return after == int.MaxValue ? null : _newLineToDocumentLine[after];
    }

    public int? CardLine(string cardId) => _cardLines.TryGetValue(cardId, out int line) ? line : null;

    /// <summary>Document line showing base-side line <paramref name="oldLine"/>, if the diff shows it.</summary>
    public int? DocumentLineForOldLine(int oldLine) => _oldLineToDocumentLine.TryGetValue(oldLine, out int line) ? line : null;

    public int? DocumentLineFor(LineSide side, int line) =>
        side == LineSide.Left ? DocumentLineForOldLine(line) ?? DocumentLineForNewLine(line) : DocumentLineForNewLine(line);

    /// <summary>The line on <paramref name="side"/> is in the diff (comments may only attach there).</summary>
    public bool Contains(LineSide side, int line) =>
        side == LineSide.Left
            ? _oldLineToDocumentLine.TryGetValue(line, out int documentLine) && RowAt(documentLine) is { Kind: not DiffRowKind.Added, IsOutsideDiff: false }
            : _newLineToDocumentLine.TryGetValue(line, out int newDocumentLine) && RowAt(newDocumentLine) is { IsOutsideDiff: false };

    /// <summary>
    /// The side and line a document row offers for a comment: a removed line is on the base side, anything else with a
    /// head line number on the head side; hunk headers and cards offer nothing.
    /// </summary>
    public static (LineSide Side, int Line)? CommentTarget(DiffRow? row) => row switch
    {
        { IsOutsideDiff: true } => null,
        { Kind: DiffRowKind.Removed, OldNumber: > 0 } => (LineSide.Left, row.OldNumber),
        { Kind: DiffRowKind.Added or DiffRowKind.Context, NewNumber: > 0 } => (LineSide.Right, row.NewNumber),
        _ => null,
    };

    public static DiffDocument Build(FileDiff diff, IEnumerable<(string Id, int NewLine)> cards, string? headText = null) =>
        Build(diff, cards.Select(c => new CardAnchor(c.Id, LineSide.Right, c.NewLine)), headText);

    /// <param name="cards">Review point ids and the head-side line each card sits under.</param>
    /// <param name="headText">
    /// The whole file at the PR head. When given, the unchanged code between hunks is shown as context and hunk
    /// headers are dropped, so the diff reads in place within the full file. Ignored if it can't hold the diff's
    /// head-side lines (e.g. a stale or partial copy).
    /// </param>
    /// <param name="folds">Mechanical changes to show behind a badge; see <see cref="DiffFold"/>.</param>
    public static DiffDocument Build(FileDiff diff, IEnumerable<CardAnchor> cards, string? headText = null, IReadOnlyList<DiffFold>? folds = null)
    {
        folds ??= [];
        HashSet<string> shownFolds = new HashSet<string>(StringComparer.Ordinal);
        List<CardAnchor> anchors = cards.ToList();
        Dictionary<int, List<string>> cardsBeforeLine = anchors
            .Where(c => c.Side == LineSide.Right && c.Line > 0 && c.Before)
            .GroupBy(c => c.Line)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToList());
        Dictionary<int, List<string>> cardsByLine = anchors
            .Where(c => c.Side == LineSide.Right && c.Line > 0 && !c.Before)
            .GroupBy(c => c.Line)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToList());
        Dictionary<int, List<string>> cardsByOldLine = anchors
            .Where(c => c.Side == LineSide.Left && c.Line > 0)
            .GroupBy(c => c.Line)
            .ToDictionary(g => g.Key, g => g.Select(c => c.Id).ToList());

        List<DiffRow> rows = new List<DiffRow>();
        StringBuilder text = new StringBuilder();

        void Append(DiffRow row, string content)
        {
            if (rows.Count > 0)
            {
                text.Append('\n');
            }

            rows.Add(row);
            text.Append(content);
        }

        void AppendCards(IEnumerable<string> ids)
        {
            foreach (string id in ids)
            {
                Append(new DiffRow(DiffRowKind.Card, 0, 0, id), CardPlaceholder.ToString());
            }
        }

        void AppendCode(DiffRowKind kind, int oldNumber, int newNumber, string content, bool outsideDiff = false)
        {
            // A lens stands above its member's first shown head line.
            if (newNumber > 0 && kind != DiffRowKind.Removed && cardsBeforeLine.Remove(newNumber, out List<string>? beforeIds))
            {
                AppendCards(beforeIds);
            }

            // Tabs stay tabs: the editor draws them to tab stops, and a tab is still one column for anything that maps
            // editor offsets to file columns (find, navigation).
            Append(new DiffRow(kind, oldNumber, newNumber, IsOutsideDiff: outsideDiff), content);

            // A base-side card sits under the removed (or unchanged) line it was written on.
            if (oldNumber > 0 && kind != DiffRowKind.Added && cardsByOldLine.Remove(oldNumber, out List<string>? oldIds))
            {
                AppendCards(oldIds);
            }

            if (newNumber > 0 && cardsByLine.Remove(newNumber, out List<string>? ids))
            {
                AppendCards(ids);
            }
        }

        // Cards with no line (outdated threads) lead the file.
        AppendCards(anchors.Where(c => c.Line <= 0).Select(c => c.Id));

        string[]? head = headText is null ? null : SplitLines(headText);
        if (head is not null && diff.Hunks.SelectMany(h => h.Lines).Any(l => l.NewNumber > head.Length))
        {
            head = null;
        }

        // Next head-side line not yet shown, and old-minus-new for unchanged lines between hunks.
        int nextNew = 1;
        int delta = 0;
        foreach (DiffHunk hunk in diff.Hunks.OrderBy(h => h.NewStart))
        {
            List<int> newNumbers = hunk.Lines.Where(l => l.NewNumber > 0).Select(l => l.NewNumber).ToList();
            List<int> oldNumbers = hunk.Lines.Where(l => l.OldNumber > 0).Select(l => l.OldNumber).ToList();
            if (head is not null)
            {
                // A pure deletion ("+N,0") sits after line N.
                int gapEnd = newNumbers.Count > 0 ? newNumbers.Min() - 1 : hunk.NewStart;
                for (; nextNew <= gapEnd; nextNew++)
                {
                    AppendCode(DiffRowKind.Context, nextNew + delta, nextNew, head[nextNew - 1], outsideDiff: true);
                }
            }
            else
            {
                Append(new DiffRow(DiffRowKind.HunkHeader, 0, 0), HunkLabel(hunk.Header));
            }

            foreach (DiffLine line in hunk.Lines)
            {
                if (folds.FirstOrDefault(f => f.Covers(line)) is { } fold)
                {
                    if (shownFolds.Add(fold.Id))
                    {
                        Append(new DiffRow(DiffRowKind.Card, 0, 0, fold.CardId), CardPlaceholder.ToString());
                    }

                    if (!fold.Expanded)
                    {
                        continue;
                    }
                }

                DiffRowKind kind = line.Kind switch
                {
                    DiffLineKind.Added => DiffRowKind.Added,
                    DiffLineKind.Removed => DiffRowKind.Removed,
                    _ => DiffRowKind.Context,
                };
                AppendCode(kind, line.OldNumber, line.NewNumber, line.Text);
            }

            // The last line each side consumed; the next unchanged line follows both.
            int lastNew = newNumbers.Count > 0 ? newNumbers.Max() : hunk.NewStart;
            int lastOld = oldNumbers.Count > 0 ? oldNumbers.Max() : hunk.OldStart;
            nextNew = Math.Max(nextNew, lastNew + 1);
            delta = lastOld - lastNew;
        }

        if (head is not null)
        {
            for (; nextNew <= head.Length; nextNew++)
            {
                AppendCode(DiffRowKind.Context, nextNew + delta, nextNew, head[nextNew - 1], outsideDiff: true);
            }
        }

        return new DiffDocument(diff.Path, text.ToString(), rows, isFullFile: head is not null);
    }

    /// <summary>
    /// Side by side: base on the left, head on the right, each removed run paired with the added run that
    /// replaced it. A card stays on the side its line is on; the other side gets a spacer (<c>spacer:{id}</c>) of the
    /// same height so the rows stay aligned. <see cref="SplitDocument.LeftLines"/> and
    /// <see cref="SplitDocument.RightLines"/> map each unified document line to its split line (0 when absent).
    /// </summary>
    public SplitDocument Split()
    {
        string[] lines = Text.Split('\n');
        List<(DiffRow Row, string Text)> left = new List<(DiffRow Row, string Text)>();
        List<(DiffRow Row, string Text)> right = new List<(DiffRow Row, string Text)>();
        int[] leftMap = new int[Rows.Count + 1];
        int[] rightMap = new int[Rows.Count + 1];

        void Pair((DiffRow Row, string Text, int Unified)? l, (DiffRow Row, string Text, int Unified)? r)
        {
            left.Add(l is { } a ? (a.Row, a.Text) : (new DiffRow(DiffRowKind.Filler, 0, 0), ""));
            right.Add(r is { } b ? (b.Row, b.Text) : (new DiffRow(DiffRowKind.Filler, 0, 0), ""));
            if (l is { } x)
            {
                leftMap[x.Unified] = left.Count;
            }

            if (r is { } y)
            {
                rightMap[y.Unified] = right.Count;
            }
        }

        void Cards(IEnumerable<(string Id, int Unified)> cards, bool onLeft)
        {
            foreach ((string id, int unified) in cards)
            {
                (DiffRow, string, int unified) card = (new DiffRow(DiffRowKind.Card, 0, 0, id), CardPlaceholder.ToString(), unified);
                (DiffRow, string, int unified) spacer = (new DiffRow(DiffRowKind.Card, 0, 0, "spacer:" + id), CardPlaceholder.ToString(), unified);
                Pair(onLeft ? card : spacer, onLeft ? spacer : card);
            }
        }

        int i = 0;
        List<(string, int)> CardsAfter(ref int index)
        {
            List<(string, int)> cards = new List<(string, int)>();
            while (index < Rows.Count && Rows[index].Kind == DiffRowKind.Card)
            {
                cards.Add((Rows[index].CardId!, index + 1));
                index++;
            }

            return cards;
        }

        // Cards that lead the file (outdated threads) go across the head side.
        Cards(CardsAfter(ref i), onLeft: false);
        while (i < Rows.Count)
        {
            DiffRow row = Rows[i];
            if (row.Kind is DiffRowKind.Removed or DiffRowKind.Added)
            {
                List<(DiffRow Row, string Text, int Unified, List<(string, int)> Cards)> removed = new List<(DiffRow Row, string Text, int Unified, List<(string, int)> Cards)>();
                List<(DiffRow Row, string Text, int Unified, List<(string, int)> Cards)> added = new List<(DiffRow Row, string Text, int Unified, List<(string, int)> Cards)>();
                Dictionary<int, List<(string, int)>> above = new Dictionary<int, List<(string, int)>>();
                List<(string, int)> lenses = new List<(string, int)>();
                while (i < Rows.Count && Rows[i].Kind is DiffRowKind.Removed or DiffRowKind.Added)
                {
                    DiffRow current = Rows[i];
                    int unified = i + 1;
                    string text = lines[i];
                    i++;
                    if (current.Kind == DiffRowKind.Added && lenses.Count > 0)
                    {
                        above[added.Count] = lenses;
                        lenses = [];
                    }

                    List<(string, int)> cards = CardsAfter(ref i);

                    // A head-side lens before the next added row stands above that row, not under this one.
                    bool nextIsAdded = i < Rows.Count && Rows[i].Kind == DiffRowKind.Added;
                    if (nextIsAdded)
                    {
                        lenses.AddRange(cards.Where(c => IsLens(c.Item1)));
                        cards.RemoveAll(c => IsLens(c.Item1));
                    }

                    (current.Kind == DiffRowKind.Removed ? removed : added).Add((current, text, unified, cards));
                }

                for (int k = 0; k < Math.Max(removed.Count, added.Count); k++)
                {
                    (DiffRow, string, int)? l = k < removed.Count ? (removed[k].Row, removed[k].Text, removed[k].Unified) : null;
                    (DiffRow, string, int)? r = k < added.Count ? (added[k].Row, added[k].Text, added[k].Unified) : null;
                    if (above.Remove(k, out List<(string, int)>? lensCards))
                    {
                        Cards(lensCards, onLeft: false);
                    }

                    Pair(l, r);
                    if (k < removed.Count)
                    {
                        Cards(removed[k].Cards.Where(c => !IsLens(c.Item1)), onLeft: true);
                        Cards(removed[k].Cards.Where(c => IsLens(c.Item1)), onLeft: false);
                    }

                    if (k < added.Count)
                    {
                        Cards(added[k].Cards, onLeft: false);
                    }
                }

                continue;
            }

            (DiffRow row, string, int) single = (row, lines[i], i + 1);
            Pair(single, single);
            i++;

            // A card after an unchanged line sits on the side it was written on: base-side only if its anchor says so.
            Cards(CardsAfter(ref i), onLeft: false);
        }

        // Word highlights are found once on the unified rows and follow each line to its side.
        Dictionary<int, IReadOnlyList<LineSpan>> MapWords(int[] map)
        {
            Dictionary<int, IReadOnlyList<LineSpan>> mapped = new Dictionary<int, IReadOnlyList<LineSpan>>();
            foreach ((int line, IReadOnlyList<LineSpan> segments) in _wordChanges ??= FindWordChanges())
            {
                if (map[line] > 0)
                {
                    mapped[map[line]] = segments;
                }
            }

            return mapped;
        }

        return new SplitDocument(
            Build(Path, left.Select(x => x.Row).ToList(), left.Select(x => x.Text), IsFullFile, MapWords(leftMap)),
            Build(Path, right.Select(x => x.Row).ToList(), right.Select(x => x.Text), IsFullFile, MapWords(rightMap)),
            leftMap,
            rightMap);
    }

    /// <summary>Member lenses (<c>lens:</c> cards) belong to the head side.</summary>
    private static bool IsLens(string id) => id.StartsWith("lens:", StringComparison.Ordinal);

    private static List<DiffChange> FindChanges(IReadOnlyList<DiffRow> rows)
    {
        List<DiffChange> changes = new List<DiffChange>();
        int start = 0, end = 0, added = 0, removed = 0, fillers = 0;
        void Flush()
        {
            if (start > 0)
            {
                changes.Add(new DiffChange(start, end, added, removed, fillers));
            }

            start = end = added = removed = fillers = 0;
        }

        for (int i = 0; i < rows.Count; i++)
        {
            DiffRowKind kind = rows[i].Kind;
            if (kind is DiffRowKind.Added or DiffRowKind.Removed or DiffRowKind.Filler)
            {
                if (start == 0)
                {
                    start = i + 1;
                }

                end = i + 1;
                added += kind == DiffRowKind.Added ? 1 : 0;
                removed += kind == DiffRowKind.Removed ? 1 : 0;
                fillers += kind == DiffRowKind.Filler ? 1 : 0;
            }
            else if (kind != DiffRowKind.Card)
            {
                Flush();
            }
        }

        Flush();
        return changes;
    }

    private static DiffDocument Build(string path, IReadOnlyList<DiffRow> rows, IEnumerable<string> text, bool isFullFile, IReadOnlyDictionary<int, IReadOnlyList<LineSpan>> words) =>
        new(path, string.Join('\n', text), rows, isFullFile, words);

    /// <summary>
    /// Pairs each replaced run's removed lines with its added lines in order (as <see cref="Split"/> does; cards inside
    /// the run don't break it) and keeps the word-level differences of each pair.
    /// </summary>
    private Dictionary<int, IReadOnlyList<LineSpan>> FindWordChanges()
    {
        Dictionary<int, IReadOnlyList<LineSpan>> result = new Dictionary<int, IReadOnlyList<LineSpan>>();
        if (Rows.Count == 0)
        {
            return result;
        }

        string[] lines = Text.Split('\n');
        int i = 0;
        while (i < Rows.Count)
        {
            if (Rows[i].Kind is not (DiffRowKind.Removed or DiffRowKind.Added))
            {
                i++;
                continue;
            }

            List<int> removed = new List<int>();
            List<int> added = new List<int>();
            while (i < Rows.Count && Rows[i].Kind is DiffRowKind.Removed or DiffRowKind.Added or DiffRowKind.Card)
            {
                if (Rows[i].Kind == DiffRowKind.Removed)
                {
                    removed.Add(i);
                }
                else if (Rows[i].Kind == DiffRowKind.Added)
                {
                    added.Add(i);
                }

                i++;
            }

            for (int k = 0; k < Math.Min(removed.Count, added.Count); k++)
            {
                if (WordDiff.Compare(lines[removed[k]], lines[added[k]]) is not { } words)
                {
                    continue;
                }

                if (words.Removed.Count > 0)
                {
                    result[removed[k] + 1] = words.Removed;
                }

                if (words.Added.Count > 0)
                {
                    result[added[k] + 1] = words.Added;
                }
            }
        }

        return result;
    }

    private static string[] SplitLines(string text)
    {
        string[] lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        return text.EndsWith('\n') ? lines[..^1] : lines;
    }

    /// <summary>"@@ -18,15 +20,48 @@ public class Foo" → "@@ -18,15 +20,48 @@  public class Foo".</summary>
    private static string HunkLabel(string header)
    {
        int end = header.IndexOf("@@", 2, StringComparison.Ordinal);
        return end < 0 ? header : (header[..(end + 2)] + "  " + header[(end + 2)..].Trim()).TrimEnd();
    }
}
