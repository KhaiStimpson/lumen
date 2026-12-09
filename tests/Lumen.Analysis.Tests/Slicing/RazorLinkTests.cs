using Lumen.Domain;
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
        LinkGraph graph = Graph(
            ("Web/Pages/_ViewStart.cshtml", "@{\n    Layout = \"_Layout\";\n}\n"),
            ("Web/Pages/_ViewImports.cshtml", "@namespace Shop.Pages\n@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers\n"),
            ("Web/Pages/Shared/_Layout.cshtml", Layout),
            ("Web/Pages/Orders/Edit.cshtml", "@page\n<h1>Edit</h1>\n"));

        Link layout = Single(graph, "Web/Pages/Orders/Edit.cshtml", "Web/Pages/Shared/_Layout.cshtml");
        Assert.Equal((EdgeKind.Layout, "`Edit.cshtml` uses layout `_Layout` (set in `../_ViewStart.cshtml`)"), (layout.Kind, layout.Reason));
        Assert.False(layout.MakesMembership);
        Assert.Equal("`Edit.cshtml` runs `../_ViewStart.cshtml`", Single(graph, "Web/Pages/Orders/Edit.cshtml", "Web/Pages/_ViewStart.cshtml").Reason);
        Assert.Equal("`Edit.cshtml` takes its usings and tag helpers from `../_ViewImports.cshtml`", Single(graph, "Web/Pages/Orders/Edit.cshtml", "Web/Pages/_ViewImports.cshtml").Reason);
        Assert.Equal("`_ViewStart.cshtml` sets layout `_Layout`", Single(graph, "Web/Pages/_ViewStart.cshtml", "Web/Pages/Shared/_Layout.cshtml").Reason);
    }

    [Fact]
    public void ALayoutIsFoundByRenderBodyWhateverItsNameAndAPageCanChooseItsOwn()
    {
        LinkGraph graph = Graph(
            ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Pages/Shared/_Layout.cshtml", Layout),
            ("Pages/Shared/_AuthLayout.cshtml", "<main>@RenderBody()</main>"),
            ("Pages/Account/Login.cshtml", "@page\n@{\n    Layout = \"_AuthLayout\";\n}\n"));

        Assert.True(graph.Index.Razor["Pages/Shared/_AuthLayout.cshtml"].IsLayout);
        Assert.False(graph.Index.Razor["Pages/Shared/_AuthLayout.cshtml"].IsPartial);
        Link own = Single(graph, "Pages/Account/Login.cshtml", "Pages/Shared/_AuthLayout.cshtml");
        Assert.Equal(("`Login.cshtml` uses layout `_AuthLayout`", 3), (own.Reason, own.Line));

        // The view start's layout is overridden, not added.
        Assert.DoesNotContain(graph.From("Pages/Account/Login.cshtml"), l => l.To == "Pages/Shared/_Layout.cshtml");
    }

    [Fact]
    public void LayoutNullOptsOutAndPartialsTakeNoLayout()
    {
        LinkGraph graph = Graph(
            ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Pages/_ViewImports.cshtml", "@namespace Shop.Pages"),
            ("Pages/Shared/_Layout.cshtml", Layout),
            ("Pages/Print.cshtml", "@page\n@{ Layout = null; }\n"),
            ("Pages/Shared/_Row.cshtml", "<tr></tr>"),
            ("Pages/Shared/Components/Cart/Default.cshtml", "<div></div>"));

        Assert.DoesNotContain(graph.From("Pages/Print.cshtml"), l => l.To == "Pages/Shared/_Layout.cshtml");
        foreach (string view in new[] { "Pages/Shared/_Row.cshtml", "Pages/Shared/Components/Cart/Default.cshtml" })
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
        LinkGraph graph = Graph(
            ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Pages/Shared/_Layout.cshtml", Layout),
            ("Areas/Admin/Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Areas/Admin/Pages/Shared/_Layout.cshtml", Layout),
            ("Areas/Admin/Pages/Users/Index.cshtml", "@page\n"),
            ("Pages/Orders/_ViewStart.cshtml", "@{ Layout = \"_OrdersLayout\"; }"),
            ("Pages/Orders/_OrdersLayout.cshtml", Layout),
            ("Pages/Orders/Edit.cshtml", "@page\n"));

        List<Link> admin = graph.From("Areas/Admin/Pages/Users/Index.cshtml").Where(l => l.Kind == EdgeKind.Layout && l.Reason.Contains("uses layout", StringComparison.Ordinal)).ToList();
        Assert.Equal("Areas/Admin/Pages/Shared/_Layout.cshtml", Assert.Single(admin).To);
        List<Link> orders = graph.From("Pages/Orders/Edit.cshtml").Where(l => l.Kind == EdgeKind.Layout && l.Reason.Contains("uses layout", StringComparison.Ordinal)).ToList();
        Assert.Equal("Pages/Orders/_OrdersLayout.cshtml", Assert.Single(orders).To);

        // Both view starts run, outermost first.
        Assert.Equal(["Pages/_ViewStart.cshtml", "Pages/Orders/_ViewStart.cshtml"],
            graph.From("Pages/Orders/Edit.cshtml").Where(l => l.Reason.Contains(" runs ", StringComparison.Ordinal)).Select(l => l.To));
    }

    [Fact]
    public void AnMvcViewUsesItsLayoutButALayoutNameOffTheSearchPathDoesNotGuess()
    {
        LinkGraph graph = Graph(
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

    // ---------------------------------------------------------------- @model and types named in the view's C#

    private const string Imports = "@namespace Crm.Web.Pages\n@using Crm.Web.Services\n";

    [Fact]
    public void APartialTypedWithAPartialPageModelOrAListOfRowsLinksToTheType()
    {
        LinkGraph graph = Graph(
            ("Web/Pages/_ViewImports.cshtml", Imports),
            ("Web/Pages/Contacts/Detail.cshtml", "@page\n@model Crm.Web.Pages.Contacts.DetailModel\n"),
            ("Web/Pages/Contacts/Detail.cshtml.cs", "namespace Crm.Web.Pages.Contacts; public partial class DetailModel : PageModel { }"),
            ("Web/Pages/Contacts/Detail.Compose.cshtml.cs", "namespace Crm.Web.Pages.Contacts; public partial class DetailModel { }"),
            ("Web/Pages/Bulk/Detail.cshtml.cs", "namespace Crm.Web.Pages.Bulk; public class DetailModel : PageModel { }"),
            ("Web/Pages/Contacts/_Sidebar.cshtml", "@model Crm.Web.Pages.Contacts.DetailModel\n<aside></aside>"),

            // Bare: Razor compiles Pages/Contacts/* into Crm.Web.Pages.Contacts, so Contacts' DetailModel is the one it sees.
            ("Web/Pages/Contacts/_Header.cshtml", "@model DetailModel\n<h1></h1>"),
            ("Web/Pages/Shared/_Sources.cshtml", "@model IReadOnlyList<SourceLink>\n<ul></ul>"),
            ("Web/Services/SourceLink.cs", "namespace Crm.Web.Services; public sealed record SourceLink(string Url);"));

        Assert.Equal("`_Sidebar.cshtml` is typed with `@model Crm.Web.Pages.Contacts.DetailModel`", Single(graph, "Web/Pages/Contacts/_Sidebar.cshtml", "Web/Pages/Contacts/Detail.cshtml.cs").Reason);
        Assert.Equal(EdgeKind.References, Single(graph, "Web/Pages/Contacts/_Header.cshtml", "Web/Pages/Contacts/Detail.cshtml.cs").Kind);
        Assert.DoesNotContain(graph.From("Web/Pages/Contacts/_Header.cshtml"), l => l.To.Contains("Bulk", StringComparison.Ordinal) || l.To.Contains("Compose", StringComparison.Ordinal));
        Assert.Equal("`_Sources.cshtml` is typed with `@model IReadOnlyList<SourceLink>`", Single(graph, "Web/Pages/Shared/_Sources.cshtml", "Web/Services/SourceLink.cs").Reason);
    }

    [Fact]
    public void APageIsPairedWithEveryFileOfItsPartialPageModelAndAPartialTypedWithItLinksToTheOwnCodeBehind()
    {
        LinkGraph graph = Graph(
            ("Web/Pages/_ViewImports.cshtml", Imports),
            ("Web/Pages/Contacts/Detail.cshtml", "@page\n@model Crm.Web.Pages.Contacts.DetailModel\n<partial name=\"_Sidebar\" />\n"),
            ("Web/Pages/Contacts/Detail.Compose.cshtml.cs", "namespace Crm.Web.Pages.Contacts; public partial class DetailModel { public void OnPostSendAsync() { } }"),
            ("Web/Pages/Contacts/Detail.cshtml.cs", "namespace Crm.Web.Pages.Contacts; public partial class DetailModel : PageModel { }"),
            ("Web/Pages/Bulk/Detail.cshtml", "@page\n"),
            ("Web/Pages/Bulk/Detail.cshtml.cs", "namespace Crm.Web.Pages.Bulk; public class DetailModel : PageModel { }"),
            ("Web/Pages/Contacts/_Sidebar.cshtml", "@model Crm.Web.Pages.Contacts.DetailModel\n<aside></aside>"));

        Link part = Single(graph, "Web/Pages/Contacts/Detail.cshtml", "Web/Pages/Contacts/Detail.Compose.cshtml.cs");
        Assert.Equal((EdgeKind.PageModel, "page `Contacts/Detail` has more of its PageModel `DetailModel` in `Detail.Compose.cshtml.cs`"), (part.Kind, part.Reason));
        Assert.Equal(EdgeKind.PageModel, Single(graph, "Web/Pages/Contacts/Detail.Compose.cshtml.cs", "Web/Pages/Contacts/Detail.cshtml").Kind);
        Assert.DoesNotContain(graph.From("Web/Pages/Bulk/Detail.cshtml"), l => l.To.Contains("Contacts", StringComparison.Ordinal));

        // Declared first in the index, but the partial links to the page's own code-behind.
        Assert.Single(graph.From("Web/Pages/Contacts/_Sidebar.cshtml"), l => l.To == "Web/Pages/Contacts/Detail.cshtml.cs");
        Assert.DoesNotContain(graph.From("Web/Pages/Contacts/_Sidebar.cshtml"), l => l.To == "Web/Pages/Contacts/Detail.Compose.cshtml.cs");
    }

    [Fact]
    public void TypesTheViewsCodeNamesLinkWhenTheyResolve()
    {
        LinkGraph graph = Graph(
            ("Web/Pages/_ViewImports.cshtml", Imports),
            ("Web/Services/Icons.cs", "namespace Crm.Web.Services; public static class Icons { }"),
            ("Web/Services/MergeFields.cs", "namespace Crm.Web.Services; public static class MergeFields { }"),
            ("Web/Services/TimelineFilter.cs", "namespace Crm.Web.Services; public enum TimelineFilter { All }"),
            ("Web/Pages/Contacts/TriageBarModel.cs", "namespace Crm.Web.Pages.Contacts; public sealed record TriageBarModel(int Count);"),
            ("Web/Pages/Contacts/Detail.cshtml", """
                @page
                @{ var all = TimelineFilter.All; }
                <button>@Icons.Render("pin") Pin</button>
                <partial name="_TriageBar" model="@(new TriageBarModel(Model.Count))" />
                @foreach (var field in MergeFields.KnownFields) { <option>@field</option> }
                """));

        Dictionary<string, (string Reason, int Line)> uses = graph.From("Web/Pages/Contacts/Detail.cshtml").Where(l => l.Kind == EdgeKind.References).ToDictionary(l => l.To, l => (l.Reason, l.Line));
        Assert.Equal(("`Detail.cshtml` uses `TimelineFilter`", 2), uses["Web/Services/TimelineFilter.cs"]);
        Assert.Equal(("`Detail.cshtml` uses `Icons`", 3), uses["Web/Services/Icons.cs"]);
        Assert.Equal(("`Detail.cshtml` uses `TriageBarModel`", 4), uses["Web/Pages/Contacts/TriageBarModel.cs"]);
        Assert.Equal(("`Detail.cshtml` uses `MergeFields`", 5), uses["Web/Services/MergeFields.cs"]);
        Assert.True(graph.From("Web/Pages/Contacts/Detail.cshtml").Single(l => l.To == "Web/Services/Icons.cs").MakesMembership);
    }

    [Fact]
    public void ProseEmailsCommentsEscapesAndMembersNeverNameATypeAndAnAmbiguousNameLinksNowhere()
    {
        LinkGraph graph = Graph(
            ("Web/Pages/_ViewImports.cshtml", Imports),
            ("Web/Services/Icons.cs", "namespace Crm.Web.Services; public static class Icons { }"),
            ("Web/Services/Contact.cs", "namespace Crm.Web.Services; public class Contact { }"),
            ("Web/Reports/Exporter.cs", "namespace Crm.Web.Reports; public class Exporter { }"),
            ("Web/Billing/Exporter.cs", "namespace Crm.Web.Billing; public class Exporter { }"),
            ("Web/Pages/Help.cshtml", """
                @page
                <p>Icons.Render is how a page draws icons; write to support@Icons.Render or use @@Icons.Render.</p>
                @* @Icons.Render("x") *@
                <span>@Model.Contact.Name</span> <span>@Model.Icons.Count</span>
                @{ var x = new Exporter(); }
                """));

        Assert.DoesNotContain(graph.From("Web/Pages/Help.cshtml"), l => l.Kind == EdgeKind.References);
        Assert.Empty(MarkupReaders.ReadRazor("Pages/X.cshtml", "<p>Use Icons.Render() and new Contact() in code.</p>").CodeNames);
    }

    [Fact]
    public void CodeNamesAreReadFromBlocksExpressionsAndHeadersOnly()
    {
        List<(string Value, int Line)> names = MarkupReaders.ReadRazor("Pages/X.cshtml", """
            @page
            @model IndexModel
            @functions {
                string Label(Status s) => s is Archived ? Format.Short(s) : nameof(Pending);
            }
            @if (Flags.On) { <p>Flags.Off is text</p> }
            <a href="@Url.Page("/X")">@(typeof(Widget).Name)</a>
            @await Component.InvokeAsync(nameof(CartSummary))
            """).CodeNames.Select(n => (n.Value, n.Line)).ToList();

        Assert.Equal([("Archived", 4), ("Format", 4), ("Pending", 4), ("Flags", 6), ("Widget", 7), ("CartSummary", 8)], names);
    }

    // ---------------------------------------------------------------- forms and the handlers they post to

    private static readonly (string, string)[] Contacts =
    [
        ("Pages/Contacts/Detail.cshtml", "@page \"{id:int}\"\n<partial name=\"_Actions\" />\n<partial name=\"_Timeline\" />\n"),
        ("Pages/Contacts/Detail.cshtml.cs", "namespace Crm.Pages.Contacts; public class DetailModel : PageModel { public void OnPostArchiveAsync() { } public void OnPostPinAsync() { } public void OnPostExtractAsync() { } }"),
        ("Pages/Index.cshtml", "@page\n<partial name=\"_Timeline\" />\n<form method=\"post\" asp-page=\"/Contacts/Detail\" asp-page-handler=\"Archive\"></form>\n"),
        ("Pages/Index.cshtml.cs", "namespace Crm.Pages; public class IndexModel : PageModel { public void OnPostArchiveAsync() { } public void OnPostPinAsync() { } }"),

        // Posts back to whichever page renders it.
        ("Pages/Contacts/_Actions.cshtml", "<form method=\"post\" asp-page-handler=\"Pin\"></form>\n"),

        // Rendered by both pages, but always posts to Detail.
        ("Pages/Shared/_Timeline.cshtml", "<form method=\"post\"\n      asp-page=\"/Contacts/Detail\" asp-route-id=\"@Model.Id\"\n      asp-page-handler=\"Extract\">\n</form>\n<form method=\"post\" asp-page=\"@Model.HandlerPage\" asp-page-handler=\"Pin\"></form>\n"),
    ];

    [Fact]
    public void AFormPostingToAnotherPageNeverLinksToTheSameNamedHandlerOfItsOwnPage()
    {
        LinkGraph graph = Graph(Contacts);

        // Index has its own OnPostArchiveAsync, but this form posts to Detail's.
        Assert.DoesNotContain(graph.From("Pages/Index.cshtml"), l => l.To == "Pages/Index.cshtml.cs::IndexModel.OnPostArchiveAsync");
        Assert.DoesNotContain(graph.From("Pages/Index.cshtml"), l => l.Kind == EdgeKind.Ajax);

        IReadOnlyList<HandlerRef> targets = MarkupReaders.ReadRazor("Pages/Shared/_Timeline.cshtml", Contacts[5].Item2).HandlerTargets;
        Assert.Equal([new HandlerRef("Extract", "/Contacts/Detail", 3), new HandlerRef("Pin", "@Model.HandlerPage", 5)], targets);
    }

    [Fact]
    public void APartialsFormLinksFromTheHandlerItPostsToSoThePartialJoinsThatPage()
    {
        LinkGraph graph = Graph(Contacts);

        Link literal = Single(graph, "Pages/Contacts/Detail.cshtml.cs::DetailModel.OnPostExtractAsync", "Pages/Shared/_Timeline.cshtml");
        Assert.Equal((EdgeKind.Ajax, "`OnPostExtractAsync` handles the post from `_Timeline.cshtml`", 3), (literal.Kind, literal.Reason, literal.Line));

        // No page named: the page rendering it. _Actions is rendered only by Detail.
        Link host = Single(graph, "Pages/Contacts/Detail.cshtml.cs::DetailModel.OnPostPinAsync", "Pages/Contacts/_Actions.cshtml");
        Assert.Equal("`OnPostPinAsync` handles a form in `_Actions.cshtml`, which `Contacts/Detail` renders", host.Reason);
        Assert.DoesNotContain(graph.To("Pages/Contacts/_Actions.cshtml"), l => l.From.StartsWith("Pages/Index.cshtml.cs", StringComparison.Ordinal));

        // The partial never links to the page's code: nothing of Detail is pulled into Index's slice through _Timeline.
        Assert.DoesNotContain(graph.From("Pages/Shared/_Timeline.cshtml"), l => l.MakesMembership && l.To.StartsWith("Pages/Contacts/Detail", StringComparison.Ordinal));
    }

    [Fact]
    public void APageChosenAtRunTimeGivesPossibleLinksToTheHostsWithThatHandler()
    {
        LinkGraph graph = Graph(Contacts);

        List<string> possible = graph.From("Pages/Shared/_Timeline.cshtml").Where(l => l.Kind == EdgeKind.Possible).Select(l => l.To).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(["Pages/Contacts/Detail.cshtml.cs::DetailModel.OnPostPinAsync", "Pages/Index.cshtml.cs::IndexModel.OnPostPinAsync"], possible);
        Assert.DoesNotContain(graph.All, l => l.Kind == EdgeKind.Ajax && l.To == "Pages/Shared/_Timeline.cshtml" && l.From.Contains("Pin", StringComparison.Ordinal));
    }

    [Fact]
    public void AChangedPartialJoinsTheSliceOfThePageWhoseHandlerItPostsToAndOnlyThat()
    {
        LinkGraph graph = Graph(Contacts);
        static ChangedFileFacts Changed(string path) => new(path, Lumen.Domain.FileChangeKind.Modified, new HashSet<int> { 1 }, 5, false, 5);

        SliceResult result = Slicer.Slice(graph, [Changed("Pages/Contacts/Detail.cshtml.cs"), Changed("Pages/Index.cshtml"), Changed("Pages/Shared/_Timeline.cshtml")]);

        Slice detail = Assert.Single(result.Slices, s => s.SeedPath == "Pages/Contacts/Detail.cshtml");
        Slice index = Assert.Single(result.Slices, s => s.SeedPath == "Pages/Index.cshtml");

        // Index renders the partial and Detail's handler receives its form: it is read once, shared by the two, and
        // none of Detail's code is pulled into Index.
        Slice partial = Assert.Single(result.Slices, s => s.Files.Any(f => f.Path == "Pages/Shared/_Timeline.cshtml"));
        Assert.Equal(Lumen.Domain.SliceKind.Shared, partial.Kind);
        Assert.Contains(partial.Id, detail.Uses);
        Assert.Contains(partial.Id, index.Uses);
        Assert.DoesNotContain(index.Files, f => f.Path == "Pages/Contacts/Detail.cshtml.cs");
    }

    // ---------------------------------------------------------------- partials along the search path

    [Fact]
    public void APartialResolvesAlongTheSearchPathNotToASiblingFolder()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page\n<partial name=\"_Row\" />\n<partial name=\"~/Pages/Customers/_Card.cshtml\" />\n<partial name=\"../Customers/_Card.cshtml\" />\n<partial name=\"Lines/_Total\" />\n"),

            // Closer by path, but not where Razor looks from Pages/Orders.
            ("Pages/Orders/Lines/_Row.cshtml", "<tr class=\"line\"></tr>"),
            ("Pages/Shared/_Row.cshtml", "<tr></tr>"),
            ("Pages/Customers/_Card.cshtml", "<div></div>"),
            ("Pages/Orders/Lines/_Total.cshtml", "<td></td>"));

        List<Link> partials = graph.From("Pages/Orders/Edit.cshtml").Where(l => l.Kind == EdgeKind.Partial).ToList();
        Assert.Contains(partials, l => l.To == "Pages/Shared/_Row.cshtml" && l.Line == 2);
        Assert.DoesNotContain(partials, l => l.To == "Pages/Orders/Lines/_Row.cshtml");
        Assert.Equal(2, partials.Count(l => l.To == "Pages/Customers/_Card.cshtml"));
        Assert.Contains(partials, l => l.To == "Pages/Orders/Lines/_Total.cshtml" && l.Line == 5);
    }

    [Fact]
    public void APartialNameTwoProjectsShareResolvesInTheViewsOwnProjectOrNotAtAll()
    {
        LinkGraph graph = Graph(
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

        RazorFile inline = MarkupReaders.ReadRazor("Pages/W.cshtml", "@page\n@{ ViewData[\"Title\"] = \"W\"; Layout = \"_Wide\"; }\n");
        Assert.Equal(("_Wide", 2), (inline.Layout, inline.LayoutLine));
    }

    // ---------------------------------------------------------------- attribute tag helpers

    [Fact]
    public void ATagHelperTargetingAnAttributeLinksFromEveryViewUsingItOnTheRightElement()
    {
        LinkGraph graph = Graph(
            ("TagHelpers/DatePickerTagHelper.cs", "namespace Shop.TagHelpers; [HtmlTargetElement(\"input\", Attributes = \"date-picker\")] public class DatePickerTagHelper : TagHelper { void P() { var s = \"<script src=\\\"/js/taghelpers/date-picker.js\\\"></script>\"; } }"),
            ("TagHelpers/ConfirmTagHelper.cs", "namespace Shop.TagHelpers; [HtmlTargetElement(Attributes = \"[data-confirm], confirm-text\")] public class ConfirmTagHelper : TagHelper { }"),
            ("wwwroot/js/taghelpers/date-picker.js", "$(function () { });"),
            ("Pages/Orders/Edit.cshtml", "@page\n<form>\n  <input asp-for=\"Input.Due\"\n         date-picker />\n  <button data-confirm=\"Sure?\">Delete</button>\n</form>\n"),

            // date-picker on a div is not the input helper's; text inside a value is not an attribute.
            ("Pages/Orders/Index.cshtml", "@page\n<div date-picker></div>\n<p title=\"confirm-text date-picker\">x</p>\n"));

        Link picker = Single(graph, "Pages/Orders/Edit.cshtml", "TagHelpers/DatePickerTagHelper.cs");
        Assert.Equal((EdgeKind.TagHelper, "`Edit.cshtml` uses tag helper `DatePickerTagHelper` (`date-picker` on `<input>`)", 4), (picker.Kind, picker.Reason, picker.Line));
        Assert.Equal(5, Single(graph, "Pages/Orders/Edit.cshtml", "TagHelpers/ConfirmTagHelper.cs").Line);
        Assert.DoesNotContain(graph.From("Pages/Orders/Index.cshtml"), l => l.Kind == EdgeKind.TagHelper);

        // The helper's own script is reached through it, as for element tag helpers.
        Assert.Equal(EdgeKind.Script, Single(graph, "TagHelpers/DatePickerTagHelper.cs", "wwwroot/js/taghelpers/date-picker.js").Kind);
    }

    [Fact]
    public void StartTagsGiveTheirAttributesEvenWithRazorValues()
    {
        List<(string Value, int Line)> pairs = MarkupReaders.ReadRazor("Pages/X.cshtml", "<a href=\"@Url.Page(\"/X\")\" class='c' data-id=@item.Id hidden>x</a>\n<input\n  type=\"text\"\n  date-picker />").ElementAttributes.Select(r => (r.Value, r.Line)).ToList();

        Assert.Contains(("a data-id", 1), pairs);
        Assert.Contains(("a hidden", 1), pairs);
        Assert.Contains(("input date-picker", 4), pairs);
    }

    // ---------------------------------------------------------------- WebForms paths

    private static readonly (string, string)[] WebForms =
    [
        ("Web/Default.aspx", "<%@ Page Language=\"C#\" CodeBehind=\"Default.aspx.cs\" Inherits=\"Web._Default\" MasterPageFile=\"~/Site.Master\" %>\n<%@ Register TagPrefix=\"uc\" TagName=\"Header\" Src=\"~/Controls/Header.ascx\" %>\n<script src=\"Scripts/default.js\"></script>"),
        ("Web/Default.aspx.cs", "namespace Web; public partial class _Default : System.Web.UI.Page { }"),
        ("Web/Default.aspx.designer.cs", "namespace Web; public partial class _Default { }"),
        ("Web/Admin/Default.aspx", "<%@ Page Language=\"C#\" CodeBehind=\"Default.aspx.cs\" Inherits=\"Web.Admin._Default\" MasterPageFile=\"../Site.Master\" %>\n<%@ Register TagPrefix=\"uc\" TagName=\"Header\" Src=\"Header.ascx\" %>\n<asp:ScriptManager runat=\"server\"><Scripts><asp:ScriptReference Path=\"~/Scripts/admin.js\" /></Scripts></asp:ScriptManager>"),
        ("Web/Admin/Default.aspx.cs", "namespace Web.Admin; public partial class _Default : System.Web.UI.Page { }"),
        ("Web/Site.Master", "<%@ Master Language=\"C#\" CodeBehind=\"Site.master.cs\" %>\n<script src=\"/Scripts/site.js\"></script>"),
        ("Web/Site.master.cs", "namespace Web; public partial class SiteMaster : System.Web.UI.MasterPage { }"),
        ("Web/Controls/Header.ascx", "<%@ Control Language=\"C#\" CodeBehind=\"Header.ascx.cs\" %>"),
        ("Web/Controls/PageHeader.ascx", "<%@ Control Language=\"C#\" %>"),
        ("Web/Scripts/default.js", ""),
        ("Web/Scripts/admin.js", ""),
        ("Web/Scripts/site.js", ""),
        ("Web/Scripts/mysite.js", ""),
    ];

    [Fact]
    public void AWebFormsPagesCodeBehindIsTheOneBesideItNeverAnotherFoldersSameNamedFile()
    {
        LinkGraph graph = Graph(WebForms);

        Assert.Equal(EdgeKind.PageModel, Single(graph, "Web/Admin/Default.aspx", "Web/Admin/Default.aspx.cs").Kind);
        Assert.DoesNotContain(graph.From("Web/Admin/Default.aspx"), l => l.To == "Web/Default.aspx.cs");
        Assert.DoesNotContain(graph.From("Web/Default.aspx.cs"), l => l.To == "Web/Admin/Default.aspx");
        Assert.Equal("`Default.aspx` has its designer file `Default.aspx.designer.cs`", Single(graph, "Web/Default.aspx", "Web/Default.aspx.designer.cs").Reason);
    }

    [Fact]
    public void AWebFormsPageUsesItsMasterPageAndResolvesControlsAndScriptsByPath()
    {
        LinkGraph graph = Graph(WebForms);

        Link master = Single(graph, "Web/Default.aspx", "Web/Site.Master");
        Assert.Equal((EdgeKind.Layout, "`Default.aspx` uses master page `Site.Master`", 1), (master.Kind, master.Reason, master.Line));
        Assert.Equal(EdgeKind.Layout, Single(graph, "Web/Admin/Default.aspx", "Web/Site.Master").Kind);

        Assert.Equal(EdgeKind.Partial, Single(graph, "Web/Default.aspx", "Web/Controls/Header.ascx").Kind);
        Assert.DoesNotContain(graph.From("Web/Default.aspx"), l => l.To == "Web/Controls/PageHeader.ascx");

        // "Header.ascx" is relative to Admin/, where there is none: no guess at Controls/Header.ascx.
        Assert.DoesNotContain(graph.From("Web/Admin/Default.aspx"), l => l.Kind == EdgeKind.Partial);

        Assert.Equal(EdgeKind.Script, Single(graph, "Web/Default.aspx", "Web/Scripts/default.js").Kind);
        Assert.Equal(EdgeKind.Script, Single(graph, "Web/Admin/Default.aspx", "Web/Scripts/admin.js").Kind);
        Assert.Equal(EdgeKind.SiteWide, Single(graph, "Web/Site.Master", "Web/Scripts/site.js").Kind);
        Assert.DoesNotContain(graph.From("Web/Site.Master"), l => l.To == "Web/Scripts/mysite.js");
    }
}
