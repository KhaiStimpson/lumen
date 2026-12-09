using Lumen.Domain;
using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>A page's modules and Sass sources join its slice; site-wide styles and other pages stay out of it.</summary>
public sealed class SliceFrontEndTests
{
    private static readonly (string Path, string Text)[] Repository =
    [
        ("Pages/Shared/_Layout.cshtml", "<link rel=\"stylesheet\" href=\"~/css/site.css\" />\n@RenderBody()\n<script type=\"module\" src=\"~/js/layout.js\"></script>\n"),
        ("Pages/Orders/Edit.cshtml", "@page\n<form id=\"order-form\"></form>\n<link rel=\"stylesheet\" href=\"~/css/orders-edit.css\" />\n<script type=\"module\" src=\"~/js/pages/orders-edit.js\"></script>\n"),
        ("Pages/Orders/Edit.cshtml.cs", "namespace Shop.Pages.Orders; public class EditModel : PageModel { public void OnPostSave() { } }"),
        ("Pages/Orders/Index.cshtml", "@page\n<table id=\"orders-grid\"></table>\n<script type=\"module\" src=\"~/js/pages/orders-index.js\"></script>\n"),
        ("wwwroot/js/pages/orders-edit.js", "import { initLines } from '../features/order-lines.js';\ninitLines();\n"),
        ("wwwroot/js/pages/orders-index.js", "import { initLines } from '../features/order-lines.js';\n"),
        ("wwwroot/js/features/order-lines.js", "export function initLines() { $.post('?handler=Save'); document.getElementById('orders-grid'); }\n"),
        ("wwwroot/js/layout.js", "import './features/flash.js';\n"),
        ("wwwroot/js/features/flash.js", "//"),
        ("Styles/orders-edit.scss", "@use 'abstracts/variables' as v;\n#order-form { color: v.$brand; }\n"),
        ("Styles/abstracts/_variables.scss", "$brand: #0d6efd;\n"),
        ("Styles/site.scss", "@use 'abstracts/variables';\n"),
        ("wwwroot/css/site.css", "#order-form { color: blue; }\n"),
        ("compilerconfig.json", "[ { \"outputFile\": \"wwwroot/css/site.css\", \"inputFile\": \"Styles/site.scss\" } ]"),
    ];

    private static SliceResult Slice(params string[] modified)
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Repository.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));
        return Slicer.Slice(graph, [.. modified.Select(p => new ChangedFileFacts(p, FileChangeKind.Modified, new HashSet<int> { 1 }, 5, false, 5))]);
    }

    [Fact]
    public void APagesModulesAndSassSourcesJoinItsSlice()
    {
        SliceResult result = Slice(
            "Pages/Orders/Edit.cshtml", "wwwroot/js/pages/orders-edit.js", "wwwroot/js/features/order-lines.js",
            "Styles/orders-edit.scss", "Styles/abstracts/_variables.scss");

        Slice edit = Assert.Single(result.Slices, s => s.SeedPath == "Pages/Orders/Edit.cshtml");
        Assert.Equal(
            ["Pages/Orders/Edit.cshtml", "Styles/abstracts/_variables.scss", "Styles/orders-edit.scss", "wwwroot/js/features/order-lines.js", "wwwroot/js/pages/orders-edit.js"],
            edit.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal("`orders-edit.js` imports `order-lines.js`", edit.Files.Single(f => f.Path.EndsWith("order-lines.js", StringComparison.Ordinal)).Why);

        // order-lines.js selects #orders-grid, which only the Orders/Index page declares: that page stays out.
        Assert.DoesNotContain(edit.Files, f => f.Path == "Pages/Orders/Index.cshtml");
    }

    [Fact]
    public void SiteWideStylesAndTheModulesALayoutImportsStayOutOfPageSlices()
    {
        SliceResult result = Slice("Pages/Orders/Edit.cshtml", "Styles/site.scss", "wwwroot/css/site.css", "wwwroot/js/features/flash.js");

        Slice edit = Assert.Single(result.Slices, s => s.SeedPath == "Pages/Orders/Edit.cshtml");
        Assert.Equal(["Pages/Orders/Edit.cshtml"], edit.Files.Select(f => f.Path));

        // The unchanged layout loads site.css and imports flash.js through layout.js, and site.css is built from
        // site.scss: all three reach every page, so they are read together as site-wide, each saying how it gets there.
        Slice site = Assert.Single(result.Slices, s => s.Kind == SliceKind.Supporting);
        Assert.Equal("Site-wide and startup", site.Title);
        Assert.Equal(["Styles/site.scss", "wwwroot/css/site.css", "wwwroot/js/features/flash.js"], site.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.All(site.Files, f => Assert.EndsWith(": site-wide", f.Why, StringComparison.Ordinal));
        Assert.DoesNotContain(result.Slices, s => s.Kind is SliceKind.UnlinkedUnused or SliceKind.UnlinkedUsed);
    }
}
