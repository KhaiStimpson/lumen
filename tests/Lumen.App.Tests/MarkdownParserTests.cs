using System.Diagnostics;
using Lumen.App.Markdown;
using Lumen.App.ViewModels;
using Lumen.TestSupport;

namespace Lumen.App.Tests;

/// <summary>
/// Pull request descriptions and comments are written by anyone: a megabyte of unclosed brackets or tags must render in
/// about the time it takes to read it, not stall the window.
/// </summary>
public sealed class MarkdownParserTests
{
    private const int Megabyte = 1 << 20;

    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(2);

    public static TheoryData<string> Pathological() =>
    [
        "[",
        "[a](",
        "[a](b ",
        "<a ",
        "<p",
        "<picture",
        "<a href=\"x\" ",
        "<a href=\"x\">",
        "<img ",
        "<!-",
        "**",
        "*a",
        "_a",
        "`",
        "http://",
        "</",
    ];

    [Theory]
    [MemberData(nameof(Pathological))]
    public void AMegabyteOfUnclosedMarkupRendersQuickly(string unit)
    {
        string markdown = string.Concat(Enumerable.Repeat(unit, Megabyte / unit.Length));

        Stopwatch stopwatch = Stopwatch.StartNew();
        _ = MarkdownParser.Parse(markdown).OfType<ParagraphBlock>().Sum(p => MarkdownParser.Inlines(p.Text).Count);
        _ = MarkdownText.Plain(markdown);
        stopwatch.Stop();

        ClockChecks.True(stopwatch.Elapsed < Generous, $"{unit} x {Megabyte / unit.Length} took {stopwatch.Elapsed.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void AListItemWithManyContinuationLinesRendersQuicklyAndKeepsEveryLine()
    {
        int lines = 200_000;
        string markdown = "- a\n" + string.Concat(Enumerable.Repeat("  b\n", lines));

        Stopwatch stopwatch = Stopwatch.StartNew();
        IReadOnlyList<MarkdownBlock> blocks = MarkdownParser.Parse(markdown);
        stopwatch.Stop();

        ListBlock list = Assert.IsType<ListBlock>(Assert.Single(blocks));
        Assert.Equal("a" + string.Concat(Enumerable.Repeat(" b", lines)), Assert.Single(list.Items));
        ClockChecks.True(stopwatch.Elapsed < Generous, $"took {stopwatch.Elapsed.TotalMilliseconds:F0} ms");
    }

    [Fact]
    public void LinksAndHtmlStillReadTheSameAfterTheBounds()
    {
        string html = MarkdownParser.WithoutHtml(
            "<p>See <a class=\"x\" href=\"https://x.io/f\" rel=\"y\">the <b>finding</b></a></p><picture><source srcset=\"a\"><img src=\"b\"></picture>ok<br/>done <DIV>x</DIV>");
        Assert.Equal("See [the finding](https://x.io/f)ok\ndone x", html);

        (string Text, bool Bold, bool Italic, bool Code, string? Link)[] runs = [.. MarkdownParser.Inlines("see [docs](https://x.io/a_b) and [x] [y](z w) **b** `c` https://x.io/q")];
        Assert.Contains(runs, r => r.Text == "docs" && r.Link == "https://x.io/a_b");
        Assert.Contains(runs, r => r.Text == "https://x.io/q" && r.Link == "https://x.io/q");
        Assert.Contains(runs, r => r.Text == "b" && r.Bold);
        Assert.Contains(runs, r => r.Text == "c" && r.Code);
        Assert.DoesNotContain(runs, r => r.Link == "z");
    }
}
