using Lumen.Code.Slicing;
using Lumen.Domain;

namespace Lumen.Triage.Tests.Slicing;

/// <summary>Malformed or hostile files in a pull request read as far as they go; they never throw or lose a file's links.</summary>
public sealed class HostileSlicingInputTests
{
    [Theory]
    [InlineData("@h(")]
    [InlineData("@h[")]
    [InlineData("a @Html.Raw(x")]
    [InlineData("@{ var a = @h(")]
    public void AnUnclosedImplicitExpressionEndsTheScanAtTheEndOfTheView(string text)
    {
        RazorFile view = MarkupReaders.ReadRazor("Pages/Index.cshtml", text);

        Assert.Equal("Pages/Index.cshtml", view.Path);
    }

    [Fact]
    public void AViewEndingInAnUnclosedExpressionKeepsItsLinks()
    {
        const string text = "<partial name=\"_Row\" />\n@Html.Raw(new Widget(";

        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build([new KeyValuePair<string, string>("Pages/Index.cshtml", text)]));

        RazorFile view = graph.Index.Razor["Pages/Index.cshtml"];
        Assert.Equal("_Row", Assert.Single(view.Partials).Value);
        Assert.Contains(view.CodeNames, n => n.Value == "Widget");
    }

    [Fact]
    public void AStylesheetWithUnclosedCommentsReadsTheRulesBeforeThem()
    {
        string text = "#total { color: red; }\n" + string.Concat(Enumerable.Repeat("/* x ", 1_000)) + "\n#hidden { }";

        StyleFile style = MarkupReaders.ReadStyle("wwwroot/site.css", text);

        Assert.Equal("total", Assert.Single(style.IdSelectors).Value);
    }

    [Fact]
    public void ClosedCommentsAreBlankedAndKeepLineNumbers()
    {
        const string text = "/* #a { }\n */ #b { } /* #c */\n#d { }";

        StyleFile style = MarkupReaders.ReadStyle("wwwroot/site.css", text);

        Assert.Equal([("b", 2), ("d", 3)], style.IdSelectors.Select(r => (r.Value, r.Line)));
    }

    [Fact]
    public void ATagHelperOverManyLinesIsStillReadWithinItsTag()
    {
        const string text = "<partial name=\"_Row\" model=\"new RowModel()\" />\n<script src=\"~/js/site.js\"></script>\n<link rel=\"stylesheet\" href=\"~/css/site.css\" />";

        RazorFile view = MarkupReaders.ReadRazor("Pages/Index.cshtml", text);

        Assert.Equal("_Row", Assert.Single(view.Partials).Value);
        Assert.Contains(view.CodeNames, n => n.Value == "RowModel");
        Assert.Equal(["~/js/site.js", "~/css/site.css"], view.Scripts.Select(s => s.Value));
    }

    [Fact]
    public void DuplicateChangePathsAreSlicedOnce()
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(
        [
            new KeyValuePair<string, string>("Services/OrderService.cs", "namespace Contoso.Services; public sealed class OrderService { }"),
        ]));
        ChangedFileFacts change = new("Services/OrderService.cs", FileChangeKind.Modified, new HashSet<int> { 1 }, 1, false, 1);

        SliceResult result = Slicer.Slice(graph, [change, change with { ChangedLines = 3 }]);

        Assert.Single(result.Slices.SelectMany(s => s.Files), f => f.Path == "Services/OrderService.cs");
    }
}
