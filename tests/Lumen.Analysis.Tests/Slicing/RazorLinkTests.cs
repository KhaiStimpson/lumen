using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>
/// Razor and WebForms linking beyond pages, partials and scripts: layouts, view starts and imports, and their
/// near-misses. A false link is worse than a missing one, so each rule has a case that must not link.
/// </summary>
public sealed class RazorLinkTests
{
    private static LinkGraph Graph(params (string Path, string Text)[] files) =>
        LinkResolver.Build(RepositoryIndex.Build(files.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));

    private static Link Single(LinkGraph graph, string from, string to, EdgeKind? kind = null) =>
        Assert.Single(graph.From(from), l => l.To == to && (kind is null || l.Kind == kind));

    private const string Layout = "<html><body>@RenderBody()</body></html>";

    // ---------------------------------------------------------------- layouts, _ViewStart, _ViewImports

    [Fact]
    public void APageUsesTheLayoutItsViewStartSetsAndRunsThatViewStart()
    {
        var graph = Graph(
            ("Web/Pages/_ViewStart.cshtml", "@{\n    Layout = \"_Layout\";\n}\n"),
            ("Web/Pages/_ViewImports.cshtml", "@namespace Shop.Pages\n@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers\n"),
            ("Web/Pages/Shared/_Layout.cshtml", Layout),
            ("Web/Pages/Orders/Edit.cshtml", "@page\n<h1>Edit</h1>\n"));

        var layout = Single(graph, "Web/Pages/Orders/Edit.cshtml", "Web/Pages/Shared/_Layout.cshtml");
        Assert.Equal((EdgeKind.Layout, "`Edit.cshtml` uses layout `_Layout` (set in `../_ViewStart.cshtml`)"), (layout.Kind, layout.Reason));
        Assert.False(layout.MakesMembership);
        Assert.Equal("`Edit.cshtml` runs `../_ViewStart.cshtml`", Single(graph, "Web/Pages/Orders/Edit.cshtml", "Web/Pages/_ViewStart.cshtml").Reason);
        Assert.Equal("`Edit.cshtml` takes its usings and tag helpers from `../_ViewImports.cshtml`", Single(graph, "Web/Pages/Orders/Edit.cshtml", "Web/Pages/_ViewImports.cshtml").Reason);
        Assert.Equal("`_ViewStart.cshtml` sets layout `_Layout`", Single(graph, "Web/Pages/_ViewStart.cshtml", "Web/Pages/Shared/_Layout.cshtml").Reason);
    }

    [Fact]
    public void ALayoutIsFoundByRenderBodyWhateverItsNameAndAPageCanChooseItsOwn()
    {
        var graph = Graph(
            ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Pages/Shared/_Layout.cshtml", Layout),
            ("Pages/Shared/_AuthLayout.cshtml", "<main>@RenderBody()</main>"),
            ("Pages/Account/Login.cshtml", "@page\n@{\n    Layout = \"_AuthLayout\";\n}\n"));

        Assert.True(graph.Index.Razor["Pages/Shared/_AuthLayout.cshtml"].IsLayout);
        Assert.False(graph.Index.Razor["Pages/Shared/_AuthLayout.cshtml"].IsPartial);
        var own = Single(graph, "Pages/Account/Login.cshtml", "Pages/Shared/_AuthLayout.cshtml");
        Assert.Equal(("`Login.cshtml` uses layout `_AuthLayout`", 3), (own.Reason, own.Line));

        // The view start's layout is overridden, not added.
        Assert.DoesNotContain(graph.From("Pages/Account/Login.cshtml"), l => l.To == "Pages/Shared/_Layout.cshtml");
    }

    [Fact]
    public void LayoutNullOptsOutAndPartialsTakeNoLayout()
    {
        var graph = Graph(
            ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Pages/_ViewImports.cshtml", "@namespace Shop.Pages"),
            ("Pages/Shared/_Layout.cshtml", Layout),
            ("Pages/Print.cshtml", "@page\n@{ Layout = null; }\n"),
            ("Pages/Shared/_Row.cshtml", "<tr></tr>"),
            ("Pages/Shared/Components/Cart/Default.cshtml", "<div></div>"));

        Assert.DoesNotContain(graph.From("Pages/Print.cshtml"), l => l.To == "Pages/Shared/_Layout.cshtml");
        foreach (var view in new[] { "Pages/Shared/_Row.cshtml", "Pages/Shared/Components/Cart/Default.cshtml" })
        {
            Assert.DoesNotContain(graph.From(view), l => l.To is "Pages/Shared/_Layout.cshtml" or "Pages/_ViewStart.cshtml");

            // Every view still sees its _ViewImports.
            Assert.Equal(EdgeKind.Layout, Single(graph, view, "Pages/_ViewImports.cshtml").Kind);
        }

        // A layout doesn't use itself through the view start.
        Assert.DoesNotContain(graph.From("Pages/Shared/_Layout.cshtml"), l => l.To == "Pages/Shared/_Layout.cshtml");
    }

    [Fact]
    public void TheNearestViewStartAndTheNearestLayoutWin()
    {
        var graph = Graph(
            ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Pages/Shared/_Layout.cshtml", Layout),
            ("Areas/Admin/Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Areas/Admin/Pages/Shared/_Layout.cshtml", Layout),
            ("Areas/Admin/Pages/Users/Index.cshtml", "@page\n"),
            ("Pages/Orders/_ViewStart.cshtml", "@{ Layout = \"_OrdersLayout\"; }"),
            ("Pages/Orders/_OrdersLayout.cshtml", Layout),
            ("Pages/Orders/Edit.cshtml", "@page\n"));

        var admin = graph.From("Areas/Admin/Pages/Users/Index.cshtml").Where(l => l.Kind == EdgeKind.Layout && l.Reason.Contains("uses layout", StringComparison.Ordinal)).ToList();
        Assert.Equal("Areas/Admin/Pages/Shared/_Layout.cshtml", Assert.Single(admin).To);
        var orders = graph.From("Pages/Orders/Edit.cshtml").Where(l => l.Kind == EdgeKind.Layout && l.Reason.Contains("uses layout", StringComparison.Ordinal)).ToList();
        Assert.Equal("Pages/Orders/_OrdersLayout.cshtml", Assert.Single(orders).To);

        // Both view starts run, outermost first.
        Assert.Equal(["Pages/_ViewStart.cshtml", "Pages/Orders/_ViewStart.cshtml"],
            graph.From("Pages/Orders/Edit.cshtml").Where(l => l.Reason.Contains(" runs ", StringComparison.Ordinal)).Select(l => l.To));
    }

    [Fact]
    public void AnMvcViewUsesItsLayoutButALayoutNameOffTheSearchPathDoesNotGuess()
    {
        var graph = Graph(
            ("Web/Views/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Web/Views/Shared/_Layout.cshtml", Layout),
            ("Web/Views/Home/Index.cshtml", "<h1>Home</h1>"),
            ("Web/Views/Home/_Card.cshtml", "<div></div>"),

            // Two other projects each have a _Shell; from Admin/Pages neither is on the search path.
            ("Admin/Pages/Index.cshtml", "@page\n@{ Layout = \"_Shell\"; }\n"),
            ("One/Pages/Shared/_Shell.cshtml", Layout),
            ("Two/Pages/Shared/_Shell.cshtml", Layout));

        Assert.Equal(EdgeKind.Layout, Single(graph, "Web/Views/Home/Index.cshtml", "Web/Views/Shared/_Layout.cshtml").Kind);
        Assert.DoesNotContain(graph.From("Web/Views/Home/_Card.cshtml"), l => l.To == "Web/Views/Shared/_Layout.cshtml");
        Assert.DoesNotContain(graph.From("Admin/Pages/Index.cshtml"), l => l.To.EndsWith("_Shell.cshtml", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- partials along the search path

    [Fact]
    public void APartialResolvesAlongTheSearchPathNotToASiblingFolder()
    {
        var graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page\n<partial name=\"_Row\" />\n<partial name=\"~/Pages/Customers/_Card.cshtml\" />\n<partial name=\"../Customers/_Card.cshtml\" />\n<partial name=\"Lines/_Total\" />\n"),

            // Closer by path, but not where Razor looks from Pages/Orders.
            ("Pages/Orders/Lines/_Row.cshtml", "<tr class=\"line\"></tr>"),
            ("Pages/Shared/_Row.cshtml", "<tr></tr>"),
            ("Pages/Customers/_Card.cshtml", "<div></div>"),
            ("Pages/Orders/Lines/_Total.cshtml", "<td></td>"));

        var partials = graph.From("Pages/Orders/Edit.cshtml").Where(l => l.Kind == EdgeKind.Partial).ToList();
        Assert.Contains(partials, l => l.To == "Pages/Shared/_Row.cshtml" && l.Line == 2);
        Assert.DoesNotContain(partials, l => l.To == "Pages/Orders/Lines/_Row.cshtml");
        Assert.Equal(2, partials.Count(l => l.To == "Pages/Customers/_Card.cshtml"));
        Assert.Contains(partials, l => l.To == "Pages/Orders/Lines/_Total.cshtml" && l.Line == 5);
    }

    [Fact]
    public void APartialNameTwoProjectsShareResolvesInTheViewsOwnProjectOrNotAtAll()
    {
        var graph = Graph(
            ("Shop/Pages/Index.cshtml", "@page\n<partial name=\"_Banner\" />\n"),
            ("Shop/Pages/Shared/_Banner.cshtml", "<div></div>"),
            ("Admin/Pages/Shared/_Banner.cshtml", "<div></div>"),
            ("Tools/Pages/Index.cshtml", "@page\n<partial name=\"_Banner\" />\n"),
            ("Lib/Pages/Shared/_Footer.cshtml", "<footer></footer>"),
            ("Tools/Pages/About.cshtml", "@page\n<partial name=\"_Footer\" />\n"));

        Assert.Equal(EdgeKind.Partial, Single(graph, "Shop/Pages/Index.cshtml", "Shop/Pages/Shared/_Banner.cshtml").Kind);
        Assert.DoesNotContain(graph.From("Shop/Pages/Index.cshtml"), l => l.To == "Admin/Pages/Shared/_Banner.cshtml");

        // Two candidates, neither on Tools' search path: no guess.
        Assert.DoesNotContain(graph.From("Tools/Pages/Index.cshtml"), l => l.Kind == EdgeKind.Partial);

        // One candidate in the whole repository (a Razor class library's partial): it is the one.
        Assert.Equal(EdgeKind.Partial, Single(graph, "Tools/Pages/About.cshtml", "Lib/Pages/Shared/_Footer.cshtml").Kind);
    }

    [Fact]
    public void ViewDataLayoutMemberAccessAndALayoutWordInTextAreNotAssignments()
    {
        Assert.Null(MarkupReaders.ReadRazor("Pages/X.cshtml", "@page\n@{ ViewData[\"Layout\"] = \"wide\"; var pageLayout = \"x\"; }\n<p>Layout = \"_Other\" is how you set it.</p>").Layout);
        Assert.Null(MarkupReaders.ReadRazor("Pages/Y.cshtml", "@page\n@{ ViewBag.Layout = \"x\"; Model.Layout = \"y\"; }\n").Layout);
        Assert.False(MarkupReaders.ReadRazor("Pages/Z.cshtml", "@page\n@{ ViewBag.Layout = null; }\n").NoLayout);

        var inline = MarkupReaders.ReadRazor("Pages/W.cshtml", "@page\n@{ ViewData[\"Title\"] = \"W\"; Layout = \"_Wide\"; }\n");
        Assert.Equal(("_Wide", 2), (inline.Layout, inline.LayoutLine));
    }
}
