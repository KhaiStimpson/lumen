using Lumen.Analysis.Tests.Slicing;
using Lumen.Roslyn.Symbols;
using Lumen.Roslyn.Symbols.Web;
using Lumen.TestSupport;

namespace Lumen.Analysis.Tests.Symbols;

/// <summary>
/// Views, scripts and stylesheets on the Razor Pages fixture's head: every kind of link
/// both ways, C# inside Razor through its projection, script names and stylesheet rules, with resolution floors.
/// </summary>
public sealed class MarkupNavigationTests
{
    private const string Edit = "src/Shop.Web/Pages/Orders/Edit.cshtml";
    private const string EditModel = "src/Shop.Web/Pages/Orders/Edit.cshtml.cs";
    private const string OrderLinesView = "src/Shop.Web/Pages/Shared/_OrderLines.cshtml";
    private const string Layout = "src/Shop.Web/Pages/Shared/_Layout.cshtml";
    private const string OrdersEditJs = "src/Shop.Web/wwwroot/js/pages/orders-edit.js";
    private const string OrderLinesJs = "src/Shop.Web/wwwroot/js/partials/order-lines.js";
    private const string SiteCss = "src/Shop.Web/wwwroot/css/site.css";
    private const string TagHelper = "src/Shop.Web/TagHelpers/CurrencyInputTagHelper.cs";
    private const string OrderLine = "src/Shop.Web/Data/Entities/OrderLine.cs";

    private static readonly Lazy<Task<CodeWorkspace>> Head = new(async () =>
    {
        CodeWorkspace workspace = await CodeWorkspace.BuildAsync(CodeFiles.FromDirectory(HeadDirectory));
        await workspace.WebReadyAsync();
        return workspace;
    });

    private static string HeadDirectory => Path.Combine(FixtureRepository.FixtureDirectory, "head");

    private static async Task<SymbolQueries> QueriesAsync() => new(await Head.Value, SymbolChange.From(FixtureChange.Value.Snapshot.Files));

    /// <summary>The 1-based line and 0-based column of the <paramref name="occurrence"/>th <paramref name="needle"/> in a head file (plus an offset into it).</summary>
    private static (int Line, int Column) At(string path, string needle, int occurrence = 1, int offset = 0)
    {
        string[] lines = File.ReadAllText(Path.Combine(HeadDirectory, path)).Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        int seen = 0;
        for (int i = 0; i < lines.Length; i++)
        {
            for (int at = lines[i].IndexOf(needle, StringComparison.Ordinal); at >= 0; at = lines[i].IndexOf(needle, at + 1, StringComparison.Ordinal))
            {
                if (++seen == occurrence)
                {
                    return (i + 1, at + offset);
                }
            }
        }

        throw new InvalidOperationException($"'{needle}' #{occurrence} isn't in {path}");
    }

    private static async Task<DefinitionResult> SingleDefinitionAsync(SymbolQueries queries, string path, string needle, int occurrence = 1, int offset = 1)
    {
        (int line, int column) = At(path, needle, occurrence, offset);
        return Assert.Single(await queries.DefinitionAsync(path, line, column));
    }

    private static async Task<IReadOnlyList<Usage>> UsagesAsync(SymbolQueries queries, string path, string needle, int occurrence = 1, int offset = 1)
    {
        (int line, int column) = At(path, needle, occurrence, offset);
        (UsageSubject Subject, IReadOnlyList<Usage> Usages)? found = await queries.SearchUsagesAsync(path, line, column, UsageSearch.References, null);
        return Must(found).Usages;
    }

    // ---------------------------------------------------------------- Razor links

    [Fact]
    public async Task ARazorPagesLinksGoToTheirTargetsWithReasons()
    {
        SymbolQueries queries = await QueriesAsync();
        FileSemantics file = Must(await queries.FileAsync(Edit));
        Assert.Equal("Shop.Web", file.Project);

        NavigableRun LinkAt(string needle, int offset = 0)
        {
            (int line, int column) = At(Edit, needle, offset: offset);
            return Assert.Single(file.Navigable, n => n.Line == line && n.Column == column && n.Target == NavigationTarget.Link);
        }

        NavigableRun partial = LinkAt("_OrderLines");
        Assert.Equal(OrderLinesView, partial.Place!.Path);
        Assert.Equal("_OrderLines".Length, partial.Length);
        Assert.Contains("renders partial `_OrderLines`", partial.Reason, StringComparison.Ordinal);

        NavigableRun tagHelper = LinkAt("currency-input");
        Assert.Equal(TagHelper, tagHelper.Place!.Path);
        Assert.Equal(CodeSymbolKind.Class, tagHelper.Place.Kind);
        Assert.Contains("tag helper `CurrencyInputTagHelper`", tagHelper.Reason, StringComparison.Ordinal);

        NavigableRun page = LinkAt("./Details");
        Assert.Equal("src/Shop.Web/Pages/Orders/Details.cshtml", page.Place!.Path);
        Assert.Contains("links to page `Orders/Details`", page.Reason, StringComparison.Ordinal);

        NavigableRun handler = LinkAt("Save\"", offset: 0);
        Assert.Equal(EditModel, handler.Place!.Path);
        Assert.Equal("OnPostSaveAsync(int, CancellationToken)", handler.Place.Name);
        Assert.Contains("posts to handler `Save`", handler.Reason, StringComparison.Ordinal);

        NavigableRun script = LinkAt("~/js/pages/orders-edit.js");
        Assert.Equal(OrdersEditJs, script.Place!.Path);
        Assert.Contains("loads `orders-edit.js`", script.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AViewComponentGoesToItsClassAndItsViewAndALayoutToItsScripts()
    {
        SymbolQueries queries = await QueriesAsync();

        (int line, int column) = At(Layout, "vc:cart-summary", offset: 3);
        IReadOnlyList<DefinitionResult> definitions = await queries.DefinitionAsync(Layout, line, column);
        Assert.Contains(definitions, d => d.Place.Path == "src/Shop.Web/ViewComponents/CartSummaryViewComponent.cs" && d.Place.Kind == CodeSymbolKind.Class);
        Assert.Contains(definitions, d => d.Place.Path == "src/Shop.Web/Pages/Shared/Components/CartSummary/Default.cshtml");

        DefinitionResult site = await SingleDefinitionAsync(queries, Layout, "~/js/site.js");
        Assert.Equal("src/Shop.Web/wwwroot/js/site.js", site.Place.Path);

        HoverResult hover = Must(await queries.HoverAsync(Layout, line, column));
        Assert.Contains("invokes view component `CartSummary`", hover.Link!.Reason, StringComparison.Ordinal);
        Assert.Contains("CartSummary", hover.Signature, StringComparison.Ordinal);
        Assert.NotEmpty(hover.Link.Preview);
    }

    [Fact]
    public async Task AHandlerLinkHoverShowsTheHandlersSignatureAndAPreview()
    {
        SymbolQueries queries = await QueriesAsync();
        (int line, int column) = At(Edit, "Save\"");

        HoverResult hover = Must(await queries.HoverAsync(Edit, line, column + 1));

        Assert.StartsWith("Task<IActionResult> EditModel.OnPostSaveAsync(int id", hover.Signature, StringComparison.Ordinal);
        Assert.Equal("method", hover.KindLabel);
        Assert.Contains("posts to handler `Save`", hover.Link!.Reason, StringComparison.Ordinal);
        Assert.StartsWith("    public async Task<IActionResult> OnPostSaveAsync", hover.Link.Preview, StringComparison.Ordinal);
    }

    // ---------------------------------------------------------------- C# inside Razor

    [Fact]
    public async Task CSharpInAViewNavigatesHoversAndClassifies()
    {
        SymbolQueries queries = await QueriesAsync();

        // @Model.Order.Number: Order is the page model's property, Number the entity's.
        DefinitionResult order = await SingleDefinitionAsync(queries, Edit, "Model.Order.Number", occurrence: 2, offset: "Model.".Length + 1);
        Assert.Equal(EditModel, order.Place.Path);
        Assert.Equal(CodeSymbolKind.Property, order.Place.Kind);
        DefinitionResult number = await SingleDefinitionAsync(queries, Edit, "Model.Order.Number", occurrence: 2, offset: "Model.Order.".Length + 1);
        Assert.Equal("src/Shop.Web/Data/Entities/Order.cs", number.Place.Path);

        // asp-for="Input.Status" is a model expression over EditModel.
        DefinitionResult status = await SingleDefinitionAsync(queries, Edit, "Input.Status", offset: "Input.".Length + 1);
        Assert.Equal(EditModel, status.Place.Path);
        Assert.Equal("Status", status.Place.Name);

        // @model and the model itself; Model is the page's model type.
        DefinitionResult model = await SingleDefinitionAsync(queries, Edit, "Shop.Web.Pages.Orders.EditModel", offset: "Shop.Web.Pages.Orders.".Length + 2);
        Assert.Equal(EditModel, model.Place.Path);
        DefinitionResult modelProperty = await SingleDefinitionAsync(queries, Edit, "@Model.Order.Number", offset: 2);
        Assert.Equal(EditModel, modelProperty.Place.Path);
        Assert.Equal(CodeSymbolKind.Class, modelProperty.Place.Kind);

        // @foreach (var line in Model) in the partial: line is a local of the view.
        (int line, int column) = At(OrderLinesView, "line.UnitPrice", offset: 1);
        DefinitionResult local = Assert.Single(await queries.DefinitionAsync(OrderLinesView, line, column));
        Assert.Equal(OrderLinesView, local.Place.Path);
        Assert.Equal(CodeSymbolKind.Local, local.Place.Kind);

        (int hoverLine, int hoverColumn) = At(Edit, "Model.Order.Number", 2, "Model.".Length + 1);
        HoverResult hover = Must(await queries.HoverAsync(Edit, hoverLine, hoverColumn));
        Assert.Equal("Order EditModel.Order { get; private set; }", hover.Signature);
        Assert.DoesNotContain("__LumenView", hover.Signature, StringComparison.Ordinal);

        FileSemantics file = Must(await queries.FileAsync(Edit));
        (int orderLine, int orderColumn) = At(Edit, "Model.Order.Number", 2, "Model.".Length);
        Assert.Contains(file.Classifications, c => c.Line == orderLine && c.Column == orderColumn && c.Classification == "property name");
        Assert.Contains(file.Navigable, n => n.Line == orderLine && n.Column == orderColumn && n.Target == NavigationTarget.Source && n.Place!.Path == EditModel);

        // Nothing the projection writes on its own is ever a location.
        Assert.DoesNotContain(file.Navigable, n => n.Place?.Path.Contains("lumen-razor", StringComparison.Ordinal) ?? false);
    }

    [Fact]
    public async Task FindUsagesOnAPropertyIncludesTheViewsThatReadIt()
    {
        SymbolQueries queries = await QueriesAsync();

        IReadOnlyList<Usage> usages = await UsagesAsync(queries, OrderLine, "UnitPrice");

        List<Usage> inView = usages.Where(u => u.Place.Path == OrderLinesView).ToList();
        Assert.Equal(2, inView.Count);
        Assert.All(inView, u => Assert.Equal(UsageKind.Reference, u.Kind));
        Assert.All(inView, u => Assert.Equal("_OrderLines.cshtml", u.Enclosing));
        Assert.Contains(inView, u => u.Place.LineText.Contains("line.UnitPrice", StringComparison.Ordinal) && u.Place.Length == "UnitPrice".Length);
        Assert.DoesNotContain(usages, u => u.Place.Path.Contains("lumen-razor", StringComparison.Ordinal));
    }

    // ---------------------------------------------------------------- the reverse direction

    [Fact]
    public async Task AHandlerListsTheFormsAndAjaxCallsThatReachIt()
    {
        SymbolQueries queries = await QueriesAsync();

        IReadOnlyList<Usage> usages = await UsagesAsync(queries, EditModel, "OnPostSaveAsync");

        List<Usage> requests = usages.Where(u => u.Kind == UsageKind.Request).ToList();
        Assert.Contains(requests, u => u.Place.Path == Edit && u.Enclosing.Contains("posts to handler `Save`", StringComparison.Ordinal));
        Assert.Contains(requests, u => u.Place.Path == OrdersEditJs && u.Enclosing.Contains("?handler=Save", StringComparison.Ordinal));
        Assert.Equal(UsageKind.Definition, usages[0].Kind);

        IReadOnlyList<Usage> lines = await UsagesAsync(queries, EditModel, "OnGetLinesAsync");
        Assert.Contains(lines, u => u.Kind == UsageKind.Request && u.Place.Path == OrdersEditJs);
    }

    [Fact]
    public async Task APageModelListsItsViewAndATagHelperItsElements()
    {
        SymbolQueries queries = await QueriesAsync();

        IReadOnlyList<Usage> model = await UsagesAsync(queries, EditModel, "class EditModel", offset: "class ".Length + 1);
        Usage typed = Assert.Single(model, u => u.Kind == UsageKind.ViewModel);
        Assert.Equal(Edit, typed.Place.Path);
        Assert.Equal("Edit.cshtml (@model)", typed.Enclosing);

        IReadOnlyList<Usage> helper = await UsagesAsync(queries, TagHelper, "CurrencyInputTagHelper", offset: 1);
        List<string> elements = helper.Where(u => u.Kind == UsageKind.TagHelper).Select(u => u.Place.Path).ToList();
        Assert.Contains(Edit, elements);
        Assert.Contains("src/Shop.Web/Areas/Admin/Pages/Products/Edit.cshtml", elements);
    }

    [Fact]
    public async Task APartialListsWhoRendersItAndAnElementIdTheScriptsThatSelectIt()
    {
        SymbolQueries queries = await QueriesAsync();

        // Anywhere in a partial that isn't a symbol or a link: the file itself.
        (int line, int _) = At(OrderLinesView, "<thead>");
        (UsageSubject Subject, IReadOnlyList<Usage> Usages) partial = Must(await queries.SearchUsagesAsync(OrderLinesView, line, 0, UsageSearch.References, null));
        Assert.Equal(CodeSymbolKind.File, partial.Subject.Kind);
        List<string> renders = partial.Usages.Where(u => u.Kind == UsageKind.Render).Select(u => u.Place.Path).ToList();
        Assert.Contains(Edit, renders);
        Assert.Contains("src/Shop.Web/Pages/Orders/Details.cshtml", renders);

        IReadOnlyList<Usage> total = await UsagesAsync(queries, Edit, "order-total", offset: 2);
        Assert.Equal(2, total.Count(u => u.Kind == UsageKind.Selector && u.Place.Path == OrdersEditJs));
        Assert.Contains(total, u => u.Kind == UsageKind.Definition && u.Place.Path == Edit);

        // And from the script: the element that declares the id.
        DefinitionResult element = await SingleDefinitionAsync(queries, OrdersEditJs, "#order-total", offset: 2);
        Assert.Equal(Edit, element.Place.Path);
        Assert.Equal(CodeSymbolKind.Element, element.Place.Kind);
    }

    [Fact]
    public async Task MemberLensesCountMarkupUsages()
    {
        CodeWorkspace workspace = await Head.Value;
        (int line, int _) = At(EditModel, "OnPostSaveAsync");
        SymbolQueries queries = new SymbolQueries(workspace, SymbolChange.Of(new Dictionary<string, IEnumerable<int>> { [EditModel] = [line] }));

        MemberLens lens = Assert.Single(await queries.LensesAsync(EditModel), l => l.Name == "OnPostSaveAsync");

        // The form in Edit.cshtml, the AJAX call in orders-edit.js and the test's call.
        Assert.Equal(3, lens.References);
        Assert.Equal(3, lens.OutsideChange);
    }

    // ---------------------------------------------------------------- scripts

    [Fact]
    public async Task ScriptNamesNavigateInFileAndAcrossNamespaces()
    {
        SymbolQueries queries = await QueriesAsync();

        // recalculate() in $(recalculate) goes to the function declaration.
        (int useLine, int useColumn) = At(OrderLinesJs, "$(recalculate)", offset: 3);
        DefinitionResult recalculate = Assert.Single(await queries.DefinitionAsync(OrderLinesJs, useLine, useColumn));
        Assert.Equal(At(OrderLinesJs, "function recalculate", offset: "function ".Length), (recalculate.Place.Line, recalculate.Place.Column));

        // Shop.OrderLines.render in orders-edit.js goes to the member order-lines.js defines.
        DefinitionResult render = await SingleDefinitionAsync(queries, OrdersEditJs, "Shop.OrderLines.render", offset: "Shop.OrderLines.".Length + 1);
        Assert.Equal(OrderLinesJs, render.Place.Path);

        // ?handler=Lines goes to the page handler.
        DefinitionResult handler = await SingleDefinitionAsync(queries, OrdersEditJs, "?handler=Lines");
        Assert.Equal(EditModel, handler.Place.Path);
        Assert.Equal("OnGetLinesAsync(int, CancellationToken)", handler.Place.Name);

        // The function's usages include the call from the other script, through the namespace.
        IReadOnlyList<Usage> usages = await UsagesAsync(queries, OrderLinesJs, "function render", offset: "function ".Length + 1);
        Assert.Contains(usages, u => u.Place.Path == OrdersEditJs);

        FileSemantics file = Must(await queries.FileAsync(OrderLinesJs));
        Assert.Equal(["lineTotal", "recalculate", "render", "Shop.OrderLines"], file.Outline.Select(o => o.Name));
        Assert.Contains(file.Folds, f => f.StartLine == At(OrderLinesJs, "function render").Line);
    }

    [Fact]
    public async Task ScopingFollowsJavaScript()
    {
        const string script = """
            var count = 1;
            function outer(count) {
                let inner = count + 1;
                {
                    let inner = 2;
                    use(inner);
                }
                return inner;
            }
            use(count);
            """;
        SymbolQueries queries = await SyntheticAsync(new() { ["wwwroot/js/scope.js"] = script });

        static (int, int) Find(string text, string needle, int occurrence)
        {
            string[] lines = text.Split('\n');
            int seen = 0;
            for (int i = 0; i < lines.Length; i++)
            {
                for (int at = lines[i].IndexOf(needle, StringComparison.Ordinal); at >= 0; at = lines[i].IndexOf(needle, at + 1, StringComparison.Ordinal))
                {
                    if (++seen == occurrence)
                    {
                        return (i + 1, at);
                    }
                }
            }

            throw new InvalidOperationException(needle);
        }

        async Task<(int, int)> DefinitionOf(string needle, int occurrence)
        {
            (int line, int column) = Find(script, needle, occurrence);
            DefinitionResult definition = Assert.Single(await queries.DefinitionAsync("wwwroot/js/scope.js", line, column + 1));
            return (definition.Place.Line, definition.Place.Column);
        }

        // count + 1 is the parameter; use(count) at the end is the global var.
        Assert.Equal(Find(script, "count", 2), await DefinitionOf("count", 3));
        Assert.Equal(Find(script, "count", 1), await DefinitionOf("count", 4));

        // use(inner) is the block's let; return inner is the function's.
        Assert.Equal(Find(script, "inner", 2), await DefinitionOf("inner", 3));
        Assert.Equal(Find(script, "inner", 1), await DefinitionOf("inner", 4));
    }

    [Fact]
    public async Task ModuleImportsGoToTheExportingModule()
    {
        SymbolQueries queries = await SyntheticAsync(new()
        {
            ["wwwroot/js/shared/format.js"] = "export function money(value) {\n    return value.toFixed(2);\n}\nexport const zero = 0;\n",
            ["wwwroot/js/app.js"] = "import { money as fmt, zero } from './shared/format.js';\n\nconsole.log(fmt(zero));\n",
        });

        DefinitionResult spec = Assert.Single(await queries.DefinitionAsync("wwwroot/js/app.js", 1, 40));
        Assert.Equal("wwwroot/js/shared/format.js", spec.Place.Path);

        DefinitionResult call = Assert.Single(await queries.DefinitionAsync("wwwroot/js/app.js", 3, 13));
        Assert.Equal(("wwwroot/js/shared/format.js", 1, 16), (call.Place.Path, call.Place.Line, call.Place.Column));

        IReadOnlyList<Usage> usages = Must(await queries.SearchUsagesAsync("wwwroot/js/shared/format.js", 1, 17, UsageSearch.References, null)).Usages;
        Assert.Contains(usages, u => u.Place.Path == "wwwroot/js/app.js" && u.Place.Line == 3);
    }

    // ---------------------------------------------------------------- styles

    [Fact]
    public async Task StylesheetSelectorsAndMarkupClassesGoBothWays()
    {
        SymbolQueries queries = await QueriesAsync();

        // #order-lines in a rule goes to the element declaring it.
        DefinitionResult id = await SingleDefinitionAsync(queries, SiteCss, "#order-lines .line-total", offset: 1);
        Assert.Equal(OrderLinesView, id.Place.Path);

        // .line-total in a rule goes to the markup using the class; class="… line-total" to the rule.
        DefinitionResult used = await SingleDefinitionAsync(queries, SiteCss, ".line-total", offset: 2);
        Assert.Equal(OrderLinesView, used.Place.Path);
        DefinitionResult rule = await SingleDefinitionAsync(queries, OrderLinesView, "line-total", offset: 1);
        Assert.Equal(SiteCss, rule.Place.Path);

        // Usages of the rule's class: markup and the script that selects it, never the rule's own link.
        IReadOnlyList<Usage> usages = await UsagesAsync(queries, SiteCss, ".line-total", offset: 2);
        Assert.Contains(usages, u => u.Kind == UsageKind.Markup && u.Place.Path == OrderLinesView);
        Assert.Contains(usages, u => u.Kind == UsageKind.Selector && u.Place.Path == OrderLinesJs);
        Assert.Single(usages, u => u.Place.Path == SiteCss);

        FileSemantics file = Must(await queries.FileAsync(SiteCss));
        Assert.Contains(file.Outline, o => o.Name == "@keyframes cart-pulse");
        Assert.DoesNotContain(file.Outline, o => o.Name is "0%" or "50%");
    }

    [Fact]
    public async Task SassVariablesMixinsAndImportsResolve()
    {
        SymbolQueries queries = await SyntheticAsync(new()
        {
            ["Styles/_variables.scss"] = "$brand: #0a6;\n\n@mixin card($pad: 4px) {\n    padding: $pad;\n}\n",
            ["Styles/site.scss"] = "@use 'variables';\n\n.panel {\n    color: $brand;\n    @include card;\n}\n",
        });

        DefinitionResult import = Assert.Single(await queries.DefinitionAsync("Styles/site.scss", 1, 7));
        Assert.Equal("Styles/_variables.scss", import.Place.Path);

        DefinitionResult variable = Assert.Single(await queries.DefinitionAsync("Styles/site.scss", 4, 13));
        Assert.Equal(("Styles/_variables.scss", 1, 1), (variable.Place.Path, variable.Place.Line, variable.Place.Column));

        DefinitionResult mixin = Assert.Single(await queries.DefinitionAsync("Styles/site.scss", 5, 15));
        Assert.Equal(("Styles/_variables.scss", 3), (mixin.Place.Path, mixin.Place.Line));

        IReadOnlyList<Usage> usages = Must(await queries.SearchUsagesAsync("Styles/_variables.scss", 1, 2, UsageSearch.References, null)).Usages;
        Assert.Contains(usages, u => u.Place.Path == "Styles/site.scss" && u.Place.Line == 4);
    }

    // ---------------------------------------------------------------- WebForms

    [Fact]
    public async Task WebFormsPagesGoToCodeBehindMasterPagesAndUserControls()
    {
        SymbolQueries queries = await SyntheticAsync(new()
        {
            ["Web/Orders.aspx"] = """
                <%@ Page Language="C#" MasterPageFile="~/Site.Master" CodeBehind="Orders.aspx.cs" Inherits="Shop.Legacy.OrdersPage" %>
                <%@ Register TagPrefix="uc" TagName="Header" Src="~/Controls/Header.ascx" %>
                <asp:Content runat="server" ContentPlaceHolderID="Main">
                    <uc:Header runat="server" />
                    <div id="orders"></div>
                    <script src="Scripts/orders.js"></script>
                </asp:Content>
                """,
            ["Web/Orders.aspx.cs"] = "namespace Shop.Legacy;\n\npublic partial class OrdersPage\n{\n}\n",
            ["Web/Site.Master"] = "<%@ Master Language=\"C#\" %>\n<html><body></body></html>\n",
            ["Web/Controls/Header.ascx"] = "<%@ Control Language=\"C#\" %>\n<header></header>\n",
            ["Web/Scripts/orders.js"] = "document.getElementById('orders');\n",
        });

        FileSemantics file = Must(await queries.FileAsync("Web/Orders.aspx"));
        Assert.Contains(file.Navigable, n => n.Place?.Path == "Web/Orders.aspx.cs" && n.Reason.Contains("code-behind", StringComparison.Ordinal));
        Assert.Contains(file.Navigable, n => n.Place?.Path == "Web/Orders.aspx.cs" && n.Place.Kind == CodeSymbolKind.Class);
        Assert.Contains(file.Navigable, n => n.Place?.Path == "Web/Site.Master" && n.Reason.Contains("master page", StringComparison.Ordinal));
        Assert.Equal(2, file.Navigable.Count(n => n.Place?.Path == "Web/Controls/Header.ascx"));
        Assert.Contains(file.Navigable, n => n.Place?.Path == "Web/Scripts/orders.js");

        // The page class lists the markup that inherits it.
        IReadOnlyList<Usage> usages = Must(await queries.SearchUsagesAsync("Web/Orders.aspx.cs", 3, 23, UsageSearch.References, null)).Usages;
        Assert.Contains(usages, u => u.Kind == UsageKind.ViewModel && u.Place.Path == "Web/Orders.aspx");

        // The script's id goes to the element in the page.
        DefinitionResult element = Assert.Single(await queries.DefinitionAsync("Web/Scripts/orders.js", 1, 26));
        Assert.Equal("Web/Orders.aspx", element.Place.Path);
    }

    // ---------------------------------------------------------------- outline, folds, floors

    [Fact]
    public async Task AViewHasAnOutlineAndFolds()
    {
        SymbolQueries queries = await QueriesAsync();
        FileSemantics file = Must(await queries.FileAsync(Edit));

        Assert.Contains(file.Outline, o => o.Name == "form → Save" && o.Kind == CodeSymbolKind.Element);
        Assert.Contains(file.Outline, o => o.Name == "Scripts" && o.Kind == CodeSymbolKind.Section);
        (int formLine, int _) = At(Edit, "<form");
        Assert.Contains(file.Folds, f => f.StartLine == formLine && f.EndLine == At(Edit, "</form>").Line);
        Assert.Contains(file.Folds, f => f.Label == "@{ }");
    }

    [Fact]
    public async Task ResolutionFloors()
    {
        CodeWorkspace workspace = await Head.Value;
        WebStats stats = await workspace.WebReadyAsync();

        Assert.Empty(stats.Problems);
        Assert.Equal(stats.Views, stats.ViewsProjected);
        Assert.Equal(stats.Scripts, stats.ScriptsParsed);
        Assert.Equal(new LinkResolutionCounts(4, 0, 0), stats.Links["Partial"]);
        Assert.Equal(new LinkResolutionCounts(6, 0, 0), stats.Links["Handler"]);
        Assert.Equal(new LinkResolutionCounts(2, 0, 0), stats.Links["TagHelper"]);
        Assert.Equal(new LinkResolutionCounts(1, 0, 0), stats.Links["ViewComponent"]);
        Assert.Equal(new LinkResolutionCounts(2, 0, 0), stats.Links["Layout"]);
        Assert.True(stats.Links["IdSelector"].Resolved >= 40 && stats.Links["IdSelector"].Unresolved == 0, stats.Links["IdSelector"].ToString());
        Assert.True(stats.Links["Global"].Resolved >= 30 && stats.Links["Global"].Unresolved == 0, stats.Links["Global"].ToString());
        Assert.True(stats.Links["Ajax"].Resolved >= 9 && stats.Links["Ajax"].Unresolved <= 1, stats.Links["Ajax"].ToString());

        // Only the area links without asp-area and the libman scripts (not in the repository) are unresolved.
        Assert.Equal(new LinkResolutionCounts(21, 0, 2), stats.Links["PageLink"]);
        Assert.Equal(new LinkResolutionCounts(10, 0, 5), stats.Links["Script"]);

        ResolutionSurvey survey = await ResolutionSurvey.RunAsync(workspace, TimeSpan.FromMinutes(1));
        ResolutionCounts razor = Must(survey.Markup).RazorIdentifiers;
        Assert.True(razor.Identifiers >= 500, razor.ToString());
        Assert.Equal(0, razor.Unresolved);
    }

    // ---------------------------------------------------------------- helpers

    private static async Task<SymbolQueries> SyntheticAsync(Dictionary<string, string> files)
    {
        CodeWorkspace workspace = await CodeWorkspace.BuildAsync(new CodeFiles("", [.. files.Keys], (wanted, _) =>
            Task.FromResult<IReadOnlyDictionary<string, string>>(wanted.Where(files.ContainsKey).ToDictionary(p => p, p => files[p]))));
        await workspace.WebReadyAsync();
        return new SymbolQueries(workspace, SymbolChange.None);
    }

    private static T Must<T>(T? value)
        where T : class
    {
        Assert.NotNull(value);
        return value;
    }

    private static T Must<T>(T? value)
        where T : struct
    {
        Assert.NotNull(value);
        return value.Value;
    }
}
