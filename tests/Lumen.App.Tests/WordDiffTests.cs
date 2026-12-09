using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Word-level highlights inside replaced runs.</summary>
public sealed class WordDiffTests
{
    private static string Marked(string text, IReadOnlyList<LineSpan> segments) =>
        string.Join("|", segments.Select(s => text.Substring(s.Column, s.Length)));

    [Fact]
    public void MarksTheChangedWordsOnEachSide()
    {
        const string before = "    var order = await _orderService.GetOrder(id, cancellationToken);";
        const string after = "    var order = await _orderService.GetOrderAsync(id, cancellationToken);";
        (IReadOnlyList<LineSpan> Removed, IReadOnlyList<LineSpan> Added)? words = WordDiff.Compare(before, after);

        Assert.NotNull(words);
        Assert.Equal("GetOrder", Marked(before, words.Value.Removed));
        Assert.Equal("GetOrderAsync", Marked(after, words.Value.Added));
    }

    [Fact]
    public void AnInsertionMarksOnlyTheAddedSide()
    {
        const string before = "<td>@line.Product?.Name</td>";
        const string after = "<td class=\"line-product\">@line.Product?.Name</td>";
        (IReadOnlyList<LineSpan> Removed, IReadOnlyList<LineSpan> Added) words = WordDiff.Compare(before, after)!.Value;

        Assert.Empty(words.Removed);
        Assert.Equal("class=\"line-product\"", Marked(after, words.Added));
    }

    [Fact]
    public void APairThatIsMostlyDifferentGetsNoWordMarks()
    {
        Assert.Null(WordDiff.Compare(
            "    return subtotal + tax;",
            "    return Math.Round(subtotal + tax - order.Discount, 2, MidpointRounding.ToEven);"));
        Assert.Null(WordDiff.Compare("// Format: Sku,Name,Price with a header row.", "var batch = new List<Product>(BatchSize);"));
    }

    [Fact]
    public void WhitespaceShowsOnlyWhenItIsTheWholeChange()
    {
        // Only the indentation changed: the indentation is the change.
        (IReadOnlyList<LineSpan> Removed, IReadOnlyList<LineSpan> Added) indent = WordDiff.Compare("  return x;", "    return x;")!.Value;
        Assert.Equal("  ", Marked("  return x;", indent.Removed));
        Assert.Equal("    ", Marked("    return x;", indent.Added));

        // A word changed too: the extra space beside it is noise and isn't marked on its own.
        const string before = "if (a == b)";
        const string after = "if (a  != b)";
        (IReadOnlyList<LineSpan> Removed, IReadOnlyList<LineSpan> Added) words = WordDiff.Compare(before, after)!.Value;
        Assert.Equal("==", Marked(before, words.Removed));
        Assert.Equal("!=", Marked(after, words.Added));
    }

    [Fact]
    public void IdenticalOrEmptyLinesGetNothing()
    {
        Assert.Null(WordDiff.Compare("same", "same"));
        Assert.Null(WordDiff.Compare("", "something"));
    }

    [Fact]
    public void TheDocumentPairsRemovedAndAddedLinesOfAReplacedRunAndFollowsThemIntoSplitView()
    {
        DiffHunk hunk = new DiffHunk { Header = "@@ -1,4 +1,4 @@" };
        hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.Context, OldNumber = 1, NewNumber = 1, Text = "{" });
        hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.Removed, OldNumber = 2, Text = "\tvar tax = subtotal * 0.2m;" });
        hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.Removed, OldNumber = 3, Text = "\treturn subtotal + tax;" });
        hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.Added, NewNumber = 2, Text = "\tvar tax = subtotal * rate;" });
        hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.Added, NewNumber = 3, Text = "\treturn Math.Round(subtotal + tax - discount, 2, MidpointRounding.ToEven);" });
        hunk.Lines.Add(new DiffLine { Kind = DiffLineKind.Context, OldNumber = 4, NewNumber = 4, Text = "}" });
        FileDiff diff = new FileDiff { Path = "src/Tax.cs" };
        diff.Hunks.Add(hunk);

        // A card between the removed and added lines doesn't break the run.
        DiffDocument doc = DiffDocument.Build(diff, [new CardAnchor("thread:1", LineSide.Left, 3)]);
        string[] lines = doc.Text.Split('\n');
        int removed = doc.DocumentLineForOldLine(2)!.Value;
        int added = doc.DocumentLineForNewLine(2)!.Value;
        Assert.Equal("0.2m", Marked(lines[removed - 1], doc.WordChangesAt(removed)));
        Assert.Equal("rate", Marked(lines[added - 1], doc.WordChangesAt(added)));

        // The second pair is mostly rewritten: no marks, the line colour says it all.
        Assert.Empty(doc.WordChangesAt(doc.DocumentLineForOldLine(3)!.Value));
        Assert.Empty(doc.WordChangesAt(doc.DocumentLineForNewLine(3)!.Value));
        Assert.Empty(doc.WordChangesAt(1));

        // Columns count a tab as one column.
        Assert.Equal(new LineSpan(22, 4), doc.WordChangesAt(added).Single());

        SplitDocument split = doc.Split();
        int left = split.Left.DocumentLineForOldLine(2)!.Value;
        int right = split.Right.DocumentLineForNewLine(2)!.Value;
        Assert.Equal(doc.WordChangesAt(removed), split.Left.WordChangesAt(left));
        Assert.Equal(doc.WordChangesAt(added), split.Right.WordChangesAt(right));
    }
}
