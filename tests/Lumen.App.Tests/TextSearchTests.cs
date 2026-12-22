using Lumen.App.Diff;
using Lumen.Contracts;

namespace Lumen.App.Tests;

/// <summary>Find in file's options: match case, whole word, regular expressions.</summary>
public sealed class TextSearchTests
{
    private static DiffDocument Document() => DiffDocument.Build(
        EditorHost.Diff(
            "src/Order.cs",
            (DiffLineKind.Context, 1, 1, "\tvar order = Orders.First();"),
            (DiffLineKind.Added, 0, 2, "\treturn order.OrderId; // reorder"),
            (DiffLineKind.Context, 2, 3, "}")),
        [new CardAnchor("thread:1", LineSide.Right, 2)]);

    private static IReadOnlyList<FindMatch> Find(string query, SearchOptions options) =>
        TextSearch.Search(Document(), query, options).Matches;

    [Fact]
    public void PlainFindIgnoresCaseAndCountsATabAsOneColumn()
    {
        IReadOnlyList<FindMatch> matches = Find("order", new SearchOptions());

        // Line 1 is the hunk header (never searched); the card row after line 3 is skipped too.
        Assert.Equal(
            [new FindMatch(2, 5, 5), new FindMatch(2, 13, 5), new FindMatch(3, 8, 5), new FindMatch(3, 14, 5), new FindMatch(3, 28, 5)],
            matches);
    }

    [Fact]
    public void MatchCaseAndWholeWordNarrowTheMatches()
    {
        Assert.Equal([new FindMatch(2, 13, 5), new FindMatch(3, 14, 5)], Find("Order", new SearchOptions(MatchCase: true)));
        Assert.Equal([new FindMatch(2, 5, 5), new FindMatch(3, 8, 5)], Find("order", new SearchOptions(WholeWord: true)));
        Assert.Empty(Find("Order", new SearchOptions(MatchCase: true, WholeWord: true)));
    }

    [Fact]
    public void WholeWordAppliesToEveryAlternativeOfARegularExpression()
    {
        // Without grouping, the boundary before belongs to the first alternative only, so "rder" would match inside "order".
        Assert.Equal([new FindMatch(3, 1, 6)], Find("return|rder", new SearchOptions(MatchCase: true, WholeWord: true, UseRegex: true)));
    }

    [Fact]
    public void RegularExpressionsMatchAndAnInvalidOneIsAWrittenError()
    {
        IReadOnlyList<FindMatch> matches = Find(@"Order\w*", new SearchOptions(MatchCase: true, UseRegex: true));
        Assert.Equal([new FindMatch(2, 13, 6), new FindMatch(3, 14, 7)], matches);

        SearchResult invalid = TextSearch.Search(Document(), "First(", new SearchOptions(UseRegex: true));
        Assert.Empty(invalid.Matches);
        Assert.Equal("Invalid pattern: a ( has no matching )", invalid.Error);

        // The same text without regular expressions is just text.
        Assert.Single(Find("First(", new SearchOptions()));

        // Empty matches mark nothing.
        Assert.DoesNotContain(Find("x*", new SearchOptions(UseRegex: true)), m => m.Length == 0);
    }
}
