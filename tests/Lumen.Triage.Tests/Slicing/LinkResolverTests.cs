using Lumen.Code.Slicing;

namespace Lumen.Triage.Tests.Slicing;

/// <summary>Each linking convention, its reason in words, and the near-misses that must not link.</summary>
public sealed class LinkResolverTests
{
    private static LinkGraph Graph(params (string Path, string Text)[] files) =>
        LinkResolver.Build(RepositoryIndex.Build(files.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));

    private static Link Single(LinkGraph graph, string from, string to, EdgeKind? kind = null) =>
        Assert.Single(graph.From(from), l => l.To == to && (kind is null || l.Kind == kind));

    private const string OrderService = """
        namespace Shop.Services;
        public interface IOrderService { }
        """;

    private const string OrderServiceImpl = """
        namespace Shop.Services;
        public sealed class OrderService : IOrderService { }
        """;

    [Fact]
    public void ConstructorInjectionOfAClassLinksWithItsReason()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml.cs", "using Shop.Services; namespace Shop.Pages.Orders; public class EditModel(PricingCalculator pricing) : PageModel { }"),
            ("Services/PricingCalculator.cs", "namespace Shop.Services; public sealed class PricingCalculator { }"));

        Link link = Single(graph, "Pages/Orders/Edit.cshtml.cs", "Services/PricingCalculator.cs");

        Assert.Equal(EdgeKind.Injects, link.Kind);
        Assert.Equal("`EditModel` injects `PricingCalculator`", link.Reason);
        Assert.True(link.MakesMembership);
    }

    [Fact]
    public void AnInterfaceWithOneImplementationIsFollowedToIt()
    {
        LinkGraph graph = Graph(
            ("Pages/Edit.cshtml.cs", "using Shop.Services; namespace Shop.Pages; public class EditModel : PageModel { public EditModel(IOrderService orders) { } }"),
            ("Services/IOrderService.cs", OrderService),
            ("Services/OrderService.cs", OrderServiceImpl));

        Assert.Equal("`EditModel` injects `IOrderService`", Single(graph, "Pages/Edit.cshtml.cs", "Services/IOrderService.cs").Reason);
        Link impl = Single(graph, "Pages/Edit.cshtml.cs", "Services/OrderService.cs");
        Assert.Equal((EdgeKind.Injects, "`EditModel` injects `IOrderService` → `OrderService`"), (impl.Kind, impl.Reason));
    }

    [Fact]
    public void AnInterfaceWithTwoImplementationsGivesPossibleLinksOnly()
    {
        LinkGraph graph = Graph(
            ("Pages/Checkout.cshtml.cs", "using Shop.Services; namespace Shop.Pages; public class CheckoutModel(IPaymentGateway gateway) : PageModel { }"),
            ("Services/IPaymentGateway.cs", "namespace Shop.Services; public interface IPaymentGateway { }"),
            ("Services/Card.cs", "namespace Shop.Services; public class CardPaymentGateway : IPaymentGateway { }"),
            ("Services/Bank.cs", "namespace Shop.Services; public class BankTransferPaymentGateway : IPaymentGateway { }"));

        Link card = Single(graph, "Pages/Checkout.cshtml.cs", "Services/Card.cs");
        Link bank = Single(graph, "Pages/Checkout.cshtml.cs", "Services/Bank.cs");

        Assert.Equal(EdgeKind.Possible, card.Kind);
        Assert.False(card.MakesMembership);
        Assert.False(bank.MakesMembership);
        Assert.Contains("which has 2 implementations", card.Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void AnEnumerableOfServicesIsAPossibleLink()
    {
        LinkGraph graph = Graph(
            ("Services/Runner.cs", "using System.Collections.Generic; namespace Shop.Services; public class Runner(IEnumerable<IStep> steps) { }"),
            ("Services/IStep.cs", "namespace Shop.Services; public interface IStep { }"),
            ("Services/Step.cs", "namespace Shop.Services; public class OnlyStep : IStep { }"));

        Assert.Equal(EdgeKind.Possible, Single(graph, "Services/Runner.cs", "Services/Step.cs").Kind);
    }

    [Fact]
    public void FromServicesHandlerParametersCountAsInjection()
    {
        LinkGraph graph = Graph(
            ("Pages/Export.cshtml.cs", "using Shop.Services; namespace Shop.Pages; public class ExportModel : PageModel { public void OnPost([FromServices] ExportFileNamer namer) { } }"),
            ("Services/ExportFileNamer.cs", "namespace Shop.Services; public class ExportFileNamer { }"));

        Assert.Equal("`ExportModel` takes [FromServices] `ExportFileNamer`", Single(graph, "Pages/Export.cshtml.cs", "Services/ExportFileNamer.cs", EdgeKind.Injects).Reason);
    }

    [Fact]
    public void DbSetUseLinksTheEntityAndTheContextIsADeadEnd()
    {
        LinkGraph graph = Graph(
            ("Services/InvoiceService.cs", "using Shop.Data; namespace Shop.Services; public class InvoiceService(ShopDbContext db) { public int Count() => db.Invoices.Count(); }"),
            ("Data/ShopDbContext.cs", "using Shop.Data.Entities; namespace Shop.Data; public class ShopDbContext : DbContext { public DbSet<Invoice> Invoices => Set<Invoice>(); public DbSet<Order> Orders => Set<Order>(); }"),
            ("Data/Entities/Invoice.cs", "namespace Shop.Data.Entities; public class Invoice { }"),
            ("Data/Entities/Order.cs", "namespace Shop.Data.Entities; public class Order { }"));

        Assert.Equal("`InvoiceService` uses `ShopDbContext.Invoices` → `Invoice`", Single(graph, "Services/InvoiceService.cs", "Data/Entities/Invoice.cs", EdgeKind.DbSet).Reason);
        Assert.DoesNotContain(graph.From("Services/InvoiceService.cs"), l => l.To == "Data/Entities/Order.cs");

        // The context names every entity; those names don't become edges out of it.
        Assert.DoesNotContain(graph.From("Data/ShopDbContext.cs"), l => l.MakesMembership && l.To.StartsWith("Data/Entities/", StringComparison.Ordinal));
    }

    [Fact]
    public void DuplicateEditModelNamesResolveByNamespaceAndUsings()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml.cs", "namespace Shop.Pages.Orders; public class EditModel : PageModel { public OrderDraft Draft { get; set; } }"),
            ("Pages/Orders/OrderDraft.cs", "namespace Shop.Pages.Orders; public class OrderDraft { }"),
            ("Pages/Customers/Edit.cshtml.cs", "namespace Shop.Pages.Customers; public class EditModel : PageModel { }"),
            ("Pages/Customers/OrderDraft.cs", "namespace Shop.Pages.Customers; public class OrderDraft { }"),
            ("Tests/OrdersEditModelTests.cs", "using Shop.Pages.Orders; namespace Shop.Tests; public class OrdersEditModelTests { void T() { var model = new EditModel(); } }"));

        Assert.Single(graph.From("Pages/Orders/Edit.cshtml.cs"), l => l.To == "Pages/Orders/OrderDraft.cs");
        Assert.DoesNotContain(graph.From("Pages/Orders/Edit.cshtml.cs"), l => l.To == "Pages/Customers/OrderDraft.cs");
        Link test = Single(graph, "Tests/OrdersEditModelTests.cs", "Pages/Orders/Edit.cshtml.cs");
        Assert.Equal((EdgeKind.Tests, "`OrdersEditModelTests` tests `EditModel` (constructs it)"), (test.Kind, test.Reason));
        Assert.DoesNotContain(graph.From("Tests/OrdersEditModelTests.cs"), l => l.To == "Pages/Customers/Edit.cshtml.cs");
    }

    [Fact]
    public void ANameInABodyOnlyLinksToATypeTheFileCanSee()
    {
        // `Activity.Current` is System.Diagnostics.Activity: the repository's own Activity entity is in a namespace
        // this file neither is in nor imports, so it is not what the name means.
        LinkGraph graph = Graph(
            ("Pages/Error.cshtml.cs", "using System.Diagnostics; namespace Shop.Pages; public class ErrorModel : PageModel { public string? Id; public void OnGet() { Id = Activity.Current?.Id; } }"),
            ("Pages/Audit.cshtml.cs", "using Shop.Data; namespace Shop.Pages; public class AuditModel : PageModel { public Activity? Last; }"),
            ("Pages/Feed.cshtml.cs", "namespace Shop.Pages; public class FeedModel : PageModel { public Data.Activity? Last; public Shop.Data.Activity? First; }"),
            ("Shop/Startup.cs", "namespace Shop; public class Startup { public object Seed() => new Data.Activity(); }"),
            ("Data/Activity.cs", "namespace Shop.Data; public class Activity { }"));

        Assert.DoesNotContain(graph.From("Pages/Error.cshtml.cs"), l => l.To == "Data/Activity.cs");
        Assert.DoesNotContain(graph.From("Pages/Error.cshtml.cs::ErrorModel.OnGet"), l => l.To == "Data/Activity.cs");

        // Imported, or written with its namespace (in part or in full): the same name is the entity.
        Assert.Equal("`AuditModel` uses `Activity`", Single(graph, "Pages/Audit.cshtml.cs", "Data/Activity.cs").Reason);
        Single(graph, "Pages/Feed.cshtml.cs", "Data/Activity.cs");
        Single(graph, "Shop/Startup.cs", "Data/Activity.cs");
    }

    [Fact]
    public void AMemberLocalOrLabelWithATypesNameIsNotThatType()
    {
        // `Notes` is a property here, a member of something else there, a local, an initializer label: never the class.
        LinkGraph graph = Graph(
            ("Pages/Edit.cshtml.cs", """
                using Shop.Services;
                namespace Shop.Pages;
                public class EditModel : PageModel
                {
                    public string Notes { get; set; } = "";
                    public void OnGet(Customer customer)
                    {
                        Notes = customer.Notes.Trim();
                        var Draft = new Customer { Notes = Notes, Draft = null };
                        Send(Draft, notes: Notes);
                    }
                }
                """),
            ("Pages/Print.cshtml.cs", "using Shop.Services; namespace Shop.Pages; public class PrintModel : PageModel { public string Text => Notes.Default; public object Blank() => typeof(Draft); }"),
            ("Services/Customer.cs", "namespace Shop.Services; public class Customer { public string Notes = \"\"; public object? Draft; }"),
            ("Services/Notes.cs", "namespace Shop.Services; public static class Notes { public const string Default = \"\"; }"),
            ("Services/Draft.cs", "namespace Shop.Services; public class Draft { }"));

        Assert.Equal(["Services/Customer.cs"], graph.From("Pages/Edit.cshtml.cs").Select(l => l.To).Distinct());
        Assert.DoesNotContain(graph.From("Pages/Edit.cshtml.cs::EditModel.OnGet"), l => l.To is "Services/Notes.cs" or "Services/Draft.cs");

        // Started from, or written as a type: it is the class.
        Assert.Equal(["Services/Draft.cs", "Services/Notes.cs"], graph.From("Pages/Print.cshtml.cs").Select(l => l.To).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void APartialClassIsOneTypeAndEveryFileOfItIsLinked()
    {
        LinkGraph graph = Graph(
            ("Pages/Detail.cshtml.cs", "using Shop.Services; namespace Shop.Pages; public class DetailModel(Composer composer, IRenderer renderer) : PageModel { }"),
            ("Services/Composer.cs", "namespace Shop.Services; public partial class Composer { }"),
            ("Services/Composer.Drafts.cs", "namespace Shop.Services; public partial class Composer { public void Draft() { } }"),
            ("Services/IRenderer.cs", "namespace Shop.Services; public interface IRenderer { }"),
            ("Services/Renderer.cs", "namespace Shop.Services; public partial class Renderer : IRenderer { }"),
            ("Services/Renderer.Html.cs", "namespace Shop.Services; public partial class Renderer : IRenderer { }"),
            ("tests/Shop.Tests/ComposerTests.cs", "using Shop.Services; namespace Shop.Tests; public class ComposerTests { public void Drafts() => new Composer().Draft(); }"));

        Assert.Equal("`DetailModel` injects `Composer`", Single(graph, "Pages/Detail.cshtml.cs", "Services/Composer.cs", EdgeKind.Injects).Reason);
        Single(graph, "Pages/Detail.cshtml.cs", "Services/Composer.Drafts.cs", EdgeKind.Injects);

        // Two declarations of one implementation are one implementation, not an ambiguity.
        Assert.Equal("`DetailModel` injects `IRenderer` → `Renderer`", Single(graph, "Pages/Detail.cshtml.cs", "Services/Renderer.cs", EdgeKind.Injects).Reason);
        Single(graph, "Pages/Detail.cshtml.cs", "Services/Renderer.Html.cs", EdgeKind.Injects);
        Assert.DoesNotContain(graph.From("Pages/Detail.cshtml.cs"), l => l.Kind == EdgeKind.Possible);

        Assert.Equal("`ComposerTests` tests `Composer` (constructs it)", Single(graph, "tests/Shop.Tests/ComposerTests.cs", "Services/Composer.cs", EdgeKind.Tests).Reason);
        Single(graph, "tests/Shop.Tests/ComposerTests.cs", "Services/Composer.Drafts.cs", EdgeKind.Tests);
    }

    [Fact]
    public void AnAliasOrStaticUsingMakesItsTypeVisible()
    {
        LinkGraph graph = Graph(
            ("Pages/A.cshtml.cs", "using Money = Shop.Billing.Amount; namespace Shop.Pages; public class AModel : PageModel { public Amount? Total; }"),
            ("Pages/B.cshtml.cs", "using static Shop.Billing.Rates; namespace Shop.Pages; public class BModel : PageModel { public decimal Tax => Rates.Standard; }"),
            ("Billing/Amount.cs", "namespace Shop.Billing; public class Amount { }"),
            ("Billing/Rates.cs", "namespace Shop.Billing; public static class Rates { public const decimal Standard = 0.1m; }"));

        Single(graph, "Pages/A.cshtml.cs", "Billing/Amount.cs");
        Single(graph, "Pages/B.cshtml.cs", "Billing/Rates.cs");
    }

    [Fact]
    public void AHandlerLinksToTheServicesItCallsThroughFields()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml.cs", """
                using Shop.Services;
                namespace Shop.Pages.Orders;
                public class EditModel : PageModel
                {
                    private readonly IOrderService _orders;
                    private readonly PricingCalculator _pricing;
                    public EditModel(IOrderService orders, PricingCalculator pricing) { _orders = orders; _pricing = pricing; }
                    public void OnGet() { _orders.Load(); }
                    public void OnPostSaveAsync() { _orders.Save(); _pricing.Total(); }
                }
                """),
            ("Services/IOrderService.cs", OrderService),
            ("Services/OrderService.cs", OrderServiceImpl),
            ("Services/PricingCalculator.cs", "namespace Shop.Services; public sealed class PricingCalculator { }"));

        IReadOnlyList<Link> save = graph.From("Pages/Orders/Edit.cshtml.cs::EditModel.OnPostSaveAsync");
        Assert.Contains(save, l => l.To == "Services/PricingCalculator.cs" && l.Reason == "`OnPostSaveAsync` calls `PricingCalculator` (through `_pricing`)");
        Assert.Contains(save, l => l.To == "Services/IOrderService.cs");
        Assert.Contains(save, l => l.To == "Services/OrderService.cs" && l.Reason == "`OnPostSaveAsync` calls `OrderService` (through `_orders`)");

        // OnGet never touches the calculator.
        Assert.DoesNotContain(graph.From("Pages/Orders/Edit.cshtml.cs::EditModel.OnGet"), l => l.To == "Services/PricingCalculator.cs");
    }

    [Fact]
    public void AControllersPublicMethodsAreActionsAndItsPrivateOnesAreNot()
    {
        LinkGraph graph = Graph(
            ("Controllers/OrdersController.cs", """
                using Shop.Services;
                namespace Shop.Controllers;
                public class OrdersController(PricingCalculator pricing) : ControllerBase
                {
                    public IActionResult Total() { pricing.Total(); return Ok(); }
                    [NonAction] public void Reset() { }
                    private void Helper() { pricing.Total(); }
                }
                """),
            ("Services/PricingCalculator.cs", "namespace Shop.Services; public sealed class PricingCalculator { }"));

        Assert.Equal("`Total` is an action of `OrdersController`", Single(graph, "Controllers/OrdersController.cs::OrdersController.Total", "Controllers/OrdersController.cs").Reason);
        Assert.Equal("`Total` calls `PricingCalculator` (through `pricing`)", Single(graph, "Controllers/OrdersController.cs::OrdersController.Total", "Services/PricingCalculator.cs").Reason);
        Assert.Empty(graph.From("Controllers/OrdersController.cs::OrdersController.Reset"));
        Assert.Empty(graph.From("Controllers/OrdersController.cs::OrdersController.Helper"));
    }

    [Fact]
    public void AnIntegrationTestTestsThePagesItRequests()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page \"{id:int}\"\n@model EditModel"),
            ("Pages/Orders/Index.cshtml", "@page\n@model IndexModel"),
            ("Pages/Index.cshtml", "@page"),
            ("tests/Shop.Tests/OrdersTests.cs", """
                namespace Shop.Tests;
                public class OrdersTests
                {
                    public async Task Runs(HttpClient client, int id)
                    {
                        await client.GetAsync("/Orders/Edit/5?tab=lines");
                        await client.PostAsync($"/Orders/Edit/{id}", null);
                        await client.GetAsync("/Orders/Missing");
                        await client.SendAsync(new HttpRequestMessage(HttpMethod.Get, "/Orders"));
                        Assert.Equal("/Orders/Edit", "/Orders/Edit");
                    }
                }
                """),
            ("src/Shop/Client.cs", "namespace Shop; public class Client { public Task Load(HttpClient http) => http.GetAsync(\"/Orders\"); }"));

        List<Link> links = graph.From("tests/Shop.Tests/OrdersTests.cs").Where(l => l.Kind == EdgeKind.Tests).ToList();
        Assert.Equal(["Pages/Orders/Edit.cshtml", "Pages/Orders/Index.cshtml"], links.Select(l => l.To).Order(StringComparer.Ordinal));
        Assert.Equal("`OrdersTests` tests page `Orders/Edit` (requests it)", links.Single(l => l.To == "Pages/Orders/Edit.cshtml").Reason);

        // A word that isn't a value is never trimmed off ("/Orders/Missing" is not the Orders page), and only tests count.
        Assert.Empty(graph.From("src/Shop/Client.cs"));
    }

    [Fact]
    public void AnAmbiguousNameLinksNowhere()
    {
        LinkGraph graph = Graph(
            ("Services/A.cs", "namespace One; public class Helper { }"),
            ("Services/B.cs", "namespace Two; public class Helper { }"),
            ("Services/User.cs", "namespace Three; public class User { Helper h; }"));

        Assert.DoesNotContain(graph.From("Services/User.cs"), l => l.MakesMembership);
    }

    [Fact]
    public void APageIsPairedWithItsPageModelAndItsRouteIsUsedForLinks()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page \"{id:int}\"\n@model Shop.Pages.Orders.EditModel\n<a asp-page=\"./Details\">Cancel</a>\n"),
            ("Pages/Orders/Edit.cshtml.cs", "namespace Shop.Pages.Orders; public class EditModel : PageModel { }"),
            ("Pages/Orders/Details.cshtml", "@page\n"),
            ("Pages/Orders/Details.cshtml.cs", "namespace Shop.Pages.Orders; public class DetailsModel : PageModel { }"));

        Assert.Equal("page `Orders/Edit` has its PageModel `EditModel` in `Edit.cshtml.cs`", Single(graph, "Pages/Orders/Edit.cshtml", "Pages/Orders/Edit.cshtml.cs").Reason);
        Link pageLink = Single(graph, "Pages/Orders/Edit.cshtml", "Pages/Orders/Details.cshtml");
        Assert.Equal(EdgeKind.PageLink, pageLink.Kind);
        Assert.False(pageLink.MakesMembership);
    }

    [Fact]
    public void PartialsViewComponentsTagHelpersAndTheirScriptsLink()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page\n<partial name=\"_OrderLines\" model=\"Model.Lines\" />\n<vc:cart-summary></vc:cart-summary>\n<currency-input asp-for=\"Input.Cost\" />\n"),
            ("Pages/Shared/_OrderLines.cshtml", "<table id=\"order-lines\"></table>\n<script src=\"~/js/partials/order-lines.js\"></script>\n"),
            ("ViewComponents/CartSummaryViewComponent.cs", "namespace Shop.ViewComponents; public class CartSummaryViewComponent : ViewComponent { }"),
            ("Pages/Shared/Components/CartSummary/Default.cshtml", "<div id=\"cart\"></div>"),
            ("TagHelpers/CurrencyInputTagHelper.cs", "namespace Shop.TagHelpers; [HtmlTargetElement(\"currency-input\")] public class CurrencyInputTagHelper : TagHelper { void P() { var s = \"<script src=\\\"/js/taghelpers/currency-input.js\\\"></script>\"; } }"),
            ("wwwroot/js/partials/order-lines.js", "$('#order-lines').on('click', function () { });"),
            ("wwwroot/js/taghelpers/currency-input.js", "// formats money"));

        Assert.Equal("`Edit.cshtml` renders partial `_OrderLines`", Single(graph, "Pages/Orders/Edit.cshtml", "Pages/Shared/_OrderLines.cshtml").Reason);
        Assert.Equal(EdgeKind.ViewComponent, Single(graph, "Pages/Orders/Edit.cshtml", "ViewComponents/CartSummaryViewComponent.cs").Kind);
        Assert.Equal(EdgeKind.ViewComponent, Single(graph, "Pages/Orders/Edit.cshtml", "Pages/Shared/Components/CartSummary/Default.cshtml").Kind);
        Assert.Equal("`Edit.cshtml` uses tag helper `<currency-input>` (`CurrencyInputTagHelper`)", Single(graph, "Pages/Orders/Edit.cshtml", "TagHelpers/CurrencyInputTagHelper.cs").Reason);
        Assert.Equal("`_OrderLines.cshtml` loads `order-lines.js`", Single(graph, "Pages/Shared/_OrderLines.cshtml", "wwwroot/js/partials/order-lines.js").Reason);
        Assert.Equal(EdgeKind.Script, Single(graph, "TagHelpers/CurrencyInputTagHelper.cs", "wwwroot/js/taghelpers/currency-input.js").Kind);
        Assert.Equal(EdgeKind.IdSelector, Single(graph, "wwwroot/js/partials/order-lines.js", "Pages/Shared/_OrderLines.cshtml").Kind);
    }

    [Fact]
    public void ALayoutsScriptsAreSiteWideAndNeverMakeMembership()
    {
        LinkGraph graph = Graph(
            ("Pages/Shared/_Layout.cshtml", "<html><body>@RenderBody()<script src=\"~/js/site.js\"></script></body></html>"),
            ("wwwroot/js/site.js", "window.Shop = {};"));

        Link link = Single(graph, "Pages/Shared/_Layout.cshtml", "wwwroot/js/site.js");
        Assert.Equal(EdgeKind.SiteWide, link.Kind);
        Assert.False(link.MakesMembership);
    }

    [Fact]
    public void SectionScriptsAndSrcIncludePatternsLoadPerPageScripts()
    {
        LinkGraph graph = Graph(
            ("Areas/Admin/Pages/Dashboard.cshtml", "@page\n@section Scripts {\n<script asp-src-include=\"~/js/pages/admin-dashboard*.js\"></script>\n}\n"),
            ("wwwroot/js/pages/admin-dashboard.js", "//"),
            ("wwwroot/js/pages/admin-dashboard.charts.js", "//"),
            ("wwwroot/js/pages/other.js", "//"));

        Assert.Equal(2, graph.From("Areas/Admin/Pages/Dashboard.cshtml").Count(l => l.Kind == EdgeKind.Script));
        Assert.DoesNotContain(graph.From("Areas/Admin/Pages/Dashboard.cshtml"), l => l.To.EndsWith("other.js", StringComparison.Ordinal));
    }

    [Fact]
    public void LiteralAjaxHandlerUrlsResolveToTheLoadingPagesHandlers()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page \"{id:int}\"\n<form method=\"post\" asp-page-handler=\"Save\"></form>\n@section Scripts { <script src=\"~/js/pages/orders-edit.js\"></script> }\n"),
            ("Pages/Orders/Edit.cshtml.cs", "namespace Shop.Pages.Orders; public class EditModel : PageModel { public void OnPostSaveAsync() { } public void OnGetLinesAsync() { } }"),
            ("Pages/Orders/Index.cshtml", "@page\n"),
            ("Pages/Orders/Index.cshtml.cs", "namespace Shop.Pages.Orders; public class IndexModel : PageModel { public void OnGetExportAsync() { } }"),
            ("wwwroot/js/pages/orders-edit.js", "$.post('?handler=Save', data);\n$.getJSON('/Orders/Index?handler=Export&id=' + id);\n"));

        Assert.Equal("`orders-edit.js` calls `?handler=Save` → `OnPostSaveAsync`",
            Single(graph, "wwwroot/js/pages/orders-edit.js", "Pages/Orders/Edit.cshtml.cs::EditModel.OnPostSaveAsync").Reason);
        Assert.Equal(EdgeKind.Ajax, Single(graph, "wwwroot/js/pages/orders-edit.js", "Pages/Orders/Index.cshtml.cs::IndexModel.OnGetExportAsync").Kind);
        Assert.Equal("`Edit.cshtml` posts to handler `Save` → `OnPostSaveAsync`",
            Single(graph, "Pages/Orders/Edit.cshtml", "Pages/Orders/Edit.cshtml.cs::EditModel.OnPostSaveAsync").Reason);
    }

    [Fact]
    public void UrlsBuiltAtRunTimeAndDataUrlsArePossibleLinksOnly()
    {
        LinkGraph graph = Graph(
            ("Pages/Customers/Edit.cshtml", "@page\n<div data-url=\"@Url.Page(Model.NotesPage, \"Notes\")\"></div>\n<script src=\"~/js/notes.js\"></script>\n"),
            ("Pages/Customers/Edit.cshtml.cs", "namespace Shop.Pages; public class EditModel : PageModel { public void OnGetNotes() { } }"),
            ("wwwroot/js/notes.js", "var url = $el.data('url');\n$.ajax({ url: url, type: 'POST' });\n"));

        Assert.All(graph.From("wwwroot/js/notes.js"), l => Assert.False(l.MakesMembership));
        Assert.Contains(graph.From("wwwroot/js/notes.js"), l => l.Kind == EdgeKind.Possible && l.Reason.Contains("built at run time", StringComparison.Ordinal));
        Assert.Contains(graph.From("Pages/Customers/Edit.cshtml"), l => l.Kind == EdgeKind.Possible && l.Reason.Contains("Model.NotesPage", StringComparison.Ordinal));
    }

    [Fact]
    public void AnIdDeclaredInTwoViewsIsAPossibleLink()
    {
        LinkGraph graph = Graph(
            ("Pages/A.cshtml", "<div id=\"results\"></div>"),
            ("Pages/B.cshtml", "<div id=\"results\"></div>"),
            ("wwwroot/js/results.js", "$('#results').empty();"));

        Assert.All(graph.From("wwwroot/js/results.js"), l => Assert.Equal(EdgeKind.Possible, l.Kind));
        Assert.Equal(2, graph.From("wwwroot/js/results.js").Count);
    }

    [Fact]
    public void WebFormsPagesPairWithCodeBehindAndRegisteredControls()
    {
        LinkGraph graph = Graph(
            ("Web/Orders.aspx", "<%@ Page Language=\"C#\" CodeBehind=\"Orders.aspx.cs\" Inherits=\"Web.Orders\" %>\n<%@ Register Src=\"~/Controls/OrderGrid.ascx\" TagPrefix=\"uc\" TagName=\"OrderGrid\" %>\n<script src=\"/Scripts/orders.js\"></script>\n"),
            ("Web/Orders.aspx.cs", "namespace Web; public partial class Orders : System.Web.UI.Page { }"),
            ("Web/Controls/OrderGrid.ascx", "<%@ Control Language=\"C#\" CodeBehind=\"OrderGrid.ascx.cs\" %>"),
            ("Web/Controls/OrderGrid.ascx.cs", "namespace Web.Controls; public partial class OrderGrid : System.Web.UI.UserControl { }"),
            ("Web/Scripts/orders.js", "//"));

        Assert.Equal("`Orders.aspx` has its code-behind in `Orders.aspx.cs`", Single(graph, "Web/Orders.aspx", "Web/Orders.aspx.cs").Reason);
        Assert.Equal("`Orders.aspx` registers control `OrderGrid.ascx`", Single(graph, "Web/Orders.aspx", "Web/Controls/OrderGrid.ascx").Reason);
        Assert.Equal(EdgeKind.PageModel, Single(graph, "Web/Controls/OrderGrid.ascx", "Web/Controls/OrderGrid.ascx.cs").Kind);
        Assert.Equal(EdgeKind.Script, Single(graph, "Web/Orders.aspx", "Web/Scripts/orders.js").Kind);
    }

    [Fact]
    public void ARecordsPrimaryConstructorIsDataNotInjection()
    {
        LinkGraph graph = Graph(
            ("Services/Importer.cs", "namespace S; public class Importer { public sealed record Row(Product Product); }"),
            ("Services/Product.cs", "namespace S; public class Product { }"));

        Assert.All(graph.From("Services/Importer.cs"), l => Assert.NotEqual(EdgeKind.Injects, l.Kind));
        Assert.Contains(graph.From("Services/Importer.cs"), l => l.Kind == EdgeKind.References && l.To == "Services/Product.cs");
    }

    [Fact]
    public void FixtureEdgesCarryTheirReasons()
    {
        LinkGraph graph = LinkResolver.Build(FixtureSources.Index("head"));

        Assert.All(graph.All, l => Assert.False(string.IsNullOrWhiteSpace(l.Reason)));
        Assert.Contains(graph.All, l => l.Reason == "`EditModel` injects `IOrderService` → `OrderService`" && l.From == "src/Shop.Web/Pages/Orders/Edit.cshtml.cs");
        Assert.Contains(graph.All, l => l.Kind == EdgeKind.Possible && l.From == "src/Shop.Web/Pages/Orders/Checkout.cshtml.cs" && l.To.EndsWith("CardPaymentGateway.cs", StringComparison.Ordinal));
        Assert.Contains(graph.All, l => l.Kind == EdgeKind.SiteWide && l.To == "src/Shop.Web/wwwroot/js/site.js");
    }

    [Fact]
    public void TheIndexIsBuiltIncrementallyAcrossCommits()
    {
        ParsedFileCache cache = new();
        RepositoryIndex baseIndex = RepositoryIndex.Build(FixtureSources.Read("base"), cache);
        int parsedForBase = cache.Misses;

        RepositoryIndex headIndex = RepositoryIndex.Build(FixtureSources.Read("head"), cache);

        // Unchanged files are reused as-is; only files the change touched are parsed again.
        Dictionary<string, string> before = FixtureSources.Read("base").ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
        int touched = FixtureSources.Read("head").Count(kv => RepositoryIndex.IsIndexed(kv.Key) && (!before.TryGetValue(kv.Key, out string? old) || old != kv.Value));
        Assert.Equal(touched, cache.Misses - parsedForBase);
        Assert.True(cache.Hits > 0);
        Assert.Same(baseIndex.CSharp["src/Shop.Web/Data/Entities/Product.cs"], headIndex.CSharp["src/Shop.Web/Data/Entities/Product.cs"]);
        Assert.NotSame(baseIndex.CSharp["src/Shop.Web/Program.cs"], headIndex.CSharp["src/Shop.Web/Program.cs"]);
    }

    [Fact]
    public void ARepositoryReadInPartsIsLinkedTheSameAsReadAtOnce()
    {
        RepositoryIndexBuilder parts = new(cache: null);
        foreach (KeyValuePair<string, string>[] part in FixtureSources.Read("head").Chunk(7))
        {
            parts.Add(part, CancellationToken.None);
        }

        RepositoryIndex index = parts.Build(missing: 0);

        RepositoryIndex whole = FixtureSources.Index("head");
        Assert.Equal(whole.AllPaths, index.AllPaths);
        Assert.Equal(LinkResolver.Build(whole).All, LinkResolver.Build(index).All);
    }

    [Fact]
    public void AFullParsedFileCacheKeepsWhatWasUsedLast()
    {
        ParsedFileCache cache = new(capacityChars: 3_000);
        string Text(string name) => $"class {name} {{ }}".PadRight(500);
        void Read(params string[] names) => RepositoryIndex.Build(names.Select(n => KeyValuePair.Create(n + ".cs", Text(n))), cache);

        Read("A", "B", "C");
        Read("A");
        Read("D");
        int misses = cache.Misses;

        Read("A", "C", "D");
        Assert.Equal(misses, cache.Misses);
        Read("B");
        Assert.Equal(misses + 1, cache.Misses);
    }

    [Fact]
    public void ARepositoryBiggerThanTheCacheStillReusesWhatTheCacheHolds()
    {
        ParsedFileCache cache = new(capacityChars: 5_000);
        List<KeyValuePair<string, string>> files = [.. Enumerable.Range(0, 20).Select(i => KeyValuePair.Create($"C{i}.cs", $"class C{i} {{ }}".PadRight(500)))];

        Assert.Equal(20, RepositoryIndex.Build(files, cache).CSharp.Count);
        Assert.Equal(20, RepositoryIndex.Build(files, cache).CSharp.Count);

        Assert.Equal(5, cache.Hits);
    }

    [Fact]
    public void TypesAreQualifiedByNamespaceAndMembersAreIndexed()
    {
        RepositoryIndex index = FixtureSources.Index("head");

        List<string> editModels = index.Named("EditModel").Select(t => t.QualifiedName).Order(StringComparer.Ordinal).ToList();
        Assert.Contains("Shop.Web.Pages.Orders.EditModel", editModels);
        Assert.Contains("Shop.Web.Pages.Customers.EditModel", editModels);
        Assert.True(editModels.Count >= 3);
        TypeInfo orders = index.Named("EditModel").Single(t => t.QualifiedName == "Shop.Web.Pages.Orders.EditModel");
        Assert.Contains(orders.Members, m => m.Name == "OnPostSaveAsync" && m.Kind == "method" && m.StartLine > 0);
    }

    [Fact]
    public void ALayoutsStylesheetIsSiteWide()
    {
        RazorFile view = MarkupReaders.ReadRazor("Pages/Shared/_Layout.cshtml", "<head>\n    <link rel=\"stylesheet\" href=\"~/css/site.css\" asp-append-version=\"true\" />\n</head>");
        Assert.Contains(view.Scripts, s => s.Value == "~/css/site.css");

        LinkGraph graph = Graph(("Pages/Shared/_Layout.cshtml", "<link rel=\"stylesheet\" href=\"~/css/site.css\" />"), ("wwwroot/css/site.css", ""));
        Assert.Equal(EdgeKind.SiteWide, Single(graph, "Pages/Shared/_Layout.cshtml", "wwwroot/css/site.css").Kind);
    }

    [Fact]
    public void ACommonIdGivesOneNoteNotALinkPerView()
    {
        // `#grid` in ten views: a script loaded by none of them can't be tied to one, and says so once.
        IEnumerable<(string, string)> views = Enumerable.Range(0, 10).Select(i => ($"Pages/P{i}/Index.cshtml", "@page\n<div id=\"grid\"></div>\n"));
        LinkGraph graph = Graph([.. views, ("wwwroot/js/grid.js", "$('#grid').show();\n")]);

        Link note = Assert.Single(graph.From("wwwroot/js/grid.js"));
        Assert.Equal((EdgeKind.Possible, ""), (note.Kind, note.To));
        Assert.Equal("`#grid` is declared in 10 views, too many to tie `grid.js` to one", note.Reason);
    }

    [Fact]
    public void OfTheViewsDeclaringAnIdTheOneLoadingTheScriptIsLinked()
    {
        IEnumerable<(string, string)> views = Enumerable.Range(1, 9).Select(i => ($"Pages/P{i}/Index.cshtml", "@page\n<div id=\"grid\"></div>\n"));
        LinkGraph graph = Graph(
            [.. views,
            ("Pages/Occupants/Index.cshtml", "@page\n<div id=\"grid\"></div>\n<script src=\"~/js/occupants.js\"></script>\n"),
            ("wwwroot/js/occupants.js", "$('#grid').kendoGrid({});\n")]);

        Link link = Single(graph, "wwwroot/js/occupants.js", "Pages/Occupants/Index.cshtml", EdgeKind.IdSelector);
        Assert.Equal("`occupants.js` selects `#grid`, declared in `Index.cshtml`, which loads it", link.Reason);
        Assert.DoesNotContain(graph.From("wwwroot/js/occupants.js"), l => l.To.StartsWith("Pages/P", StringComparison.Ordinal));
    }

    [Fact]
    public void MinifiedAndOversizedFilesAreKnownButNotRead()
    {
        RepositoryIndex index = RepositoryIndex.Build(
        [
            new("Scripts/kendo/kendo.all.min.js", "$('#grid').data();"),
            new("Data/Generated.cs", "namespace Shop.Data; public class Generated { }" + new string(' ', RepositoryIndex.MaxIndexedChars)),
            new("Data/Order.cs", "namespace Shop.Data; public class Order { }"),
        ]);

        Assert.Contains("Scripts/kendo/kendo.all.min.js", index.AllPaths);
        Assert.Empty(index.Scripts);
        Assert.Equal(["Data/Order.cs"], index.CSharp.Keys);
    }
}
