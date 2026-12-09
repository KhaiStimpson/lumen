using Lumen.Domain;
using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>
/// slicer/4's grouping: every changed file has one home, shared code is read once in a group named after it, code no
/// changed entry point reaches is grouped from its top file, and what isn't linked code has a group that says what it is.
/// </summary>
public sealed class SliceGroupingTests
{
    private static readonly (string Path, string Text)[] Repository =
    [
        ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
        ("Pages/Shared/_Layout.cshtml", "<html><body>@RenderBody()<script src=\"~/js/site.js\"></script></body></html>"),
        ("wwwroot/js/site.js", "console.log('site');"),
        ("Pages/Orders/Index.cshtml", "@page\n@model App.Pages.Orders.IndexModel\n<h1>Orders</h1>"),
        ("Pages/Orders/Index.cshtml.cs", "using App.Services; namespace App.Pages.Orders; public class IndexModel(OrderService orders) : PageModel { public void OnGet() { } }"),
        ("Pages/Orders/Edit.cshtml", "@page \"{id:int}\"\n@model App.Pages.Orders.EditModel\n<partial name=\"_Lines\" />"),
        ("Pages/Orders/Edit.cshtml.cs", "using App.Services; namespace App.Pages.Orders; public class EditModel(OrderService orders, EditHelper helper) : PageModel { public void OnGet() { } }"),
        ("Pages/Orders/_Lines.cshtml", "<table id=\"lines\"></table>"),
        ("Pages/Orders/Details.cshtml", "@page\n@model App.Pages.Orders.DetailsModel\n<h1>Details</h1>"),
        ("Pages/Orders/Details.cshtml.cs", "namespace App.Pages.Orders; public class DetailsModel : PageModel { public void OnGet() { } }"),
        ("Pages/Orders/Print.cshtml", "@page\n@model App.Pages.Orders.PrintModel\n<h1>Print</h1>"),
        ("Pages/Orders/Print.cshtml.cs", "namespace App.Pages.Orders; public class PrintModel : PageModel { public void OnGet() { } }"),
        ("Pages/Reports/Index.cshtml", "@page\n@model App.Pages.Reports.IndexModel\n<h1>Reports</h1>"),
        ("Pages/Reports/Index.cshtml.cs", "using App.Reports; namespace App.Pages.Reports; public class IndexModel(ReportBuilder builder) : PageModel { public void OnGet() { } }"),
        ("Services/OrderService.cs", "using App.Data; namespace App.Services; public sealed class OrderService(OrderRepository repository) { public int Count() => 1; }"),
        ("Services/EditHelper.cs", "namespace App.Services; public sealed class EditHelper { public string Label() => \"\"; }"),
        ("Data/OrderRepository.cs", "namespace App.Data; public sealed class OrderRepository { public int Count() => 1; }"),
        ("Reports/ReportBuilder.cs", "namespace App.Reports; public sealed class ReportBuilder(ReportFormatter formatter) { public string Build() => \"\"; }"),
        ("Reports/ReportFormatter.cs", "namespace App.Reports; public sealed class ReportFormatter { public ReportColumns Columns { get; } = new(); }"),
        ("Reports/ReportColumns.cs", "namespace App.Reports; public sealed class ReportColumns { public int Count => 3; }"),
        ("Mapping/EditProfile.cs", "using App.Services; namespace App.Mapping; public sealed class EditProfile { public string Map(EditHelper helper) => helper.Label(); }"),
        ("Util/Orphan.cs", "namespace App.Util; public static class Orphan { public static int Zero => 0; }"),
        ("Program.cs", "using App.Services; var builder = WebApplication.CreateBuilder(args);\nbuilder.Services.AddScoped<OrderService>();\nbuilder.Build().Run();"),
        ("tests/App.Tests/OrderServiceTests.cs", "using App.Services; using Xunit; namespace App.Tests; public class OrderServiceTests { [Fact] public void Counts() => Assert.Equal(1, new OrderService(new App.Data.OrderRepository()).Count()); }"),
        ("tests/App.Tests/EditPageTests.cs", "using Xunit; namespace App.Tests; public class EditPageTests(TestFactory factory) { [Fact] public async Task Loads() { var page = await factory.Client.GetAsync(\"/Orders/Edit/5\"); } }"),
        ("tests/App.Tests/OrdersJourneyTests.cs", "using Xunit; namespace App.Tests; public class OrdersJourneyTests { [Fact] public async Task Walks(HttpClient client) { await client.GetAsync(\"/Orders\"); await client.GetAsync($\"/Orders/Edit/{7}\"); } }"),
        ("tests/App.Tests/TestFactory.cs", "namespace App.Tests; public sealed class TestFactory { public HttpClient Client { get; } = new(); }"),
    ];

    /// <summary>Two pages; Edit brings its partial, so neither is folded into a "pages" slice.</summary>
    private static readonly string[] OrdersPages =
    [
        "Pages/Orders/Index.cshtml", "Pages/Orders/Index.cshtml.cs", "Pages/Orders/Edit.cshtml", "Pages/Orders/Edit.cshtml.cs", "Pages/Orders/_Lines.cshtml",
    ];

    private static SliceResult Slice(IEnumerable<string> changed, SlicerOptions? options = null, IEnumerable<string>? mechanical = null, IEnumerable<string>? deleted = null)
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Repository.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));
        HashSet<string> folded = (mechanical ?? []).ToHashSet(StringComparer.Ordinal);
        List<ChangedFileFacts> facts = changed.Select(p => new ChangedFileFacts(p, FileChangeKind.Modified, new HashSet<int> { 1, 2 }, 5, folded.Contains(p), folded.Contains(p) ? 0 : 5))
            .Concat((deleted ?? []).Select(p => new ChangedFileFacts(p, FileChangeKind.Deleted, new HashSet<int>(), 9, false, 9)))
            .ToList();
        return Slicer.Slice(graph, facts, options);
    }

    private static Slice Holding(SliceResult result, string path) => Assert.Single(result.Slices, s => s.Files.Any(f => f.Path == path));

    [Fact]
    public void AFileTwoPagesUseIsReadOnceInASharedGroupNamedAfterIt()
    {
        SliceResult result = Slice([.. OrdersPages, "Services/OrderService.cs", "Data/OrderRepository.cs", "Services/EditHelper.cs"]);

        // One home each: nothing is listed in two slices.
        List<string> all = result.Slices.SelectMany(s => s.Files).Select(f => f.Path).ToList();
        Assert.Equal(all.Count, all.Distinct(StringComparer.Ordinal).Count());

        Slice shared = Holding(result, "Services/OrderService.cs");
        Assert.Equal(SliceKind.Shared, shared.Kind);
        Assert.Equal("OrderService and 1 more", shared.Title);
        Assert.Equal("used by Orders / Edit and Orders / Index", shared.Caption);
        Assert.Equal("used by Orders / Edit and Orders / Index", shared.Files.Single(f => f.Path == "Services/OrderService.cs").Why);

        // What only the shared service reaches goes with it, and says how it got there.
        Assert.Equal("`OrderService` injects `OrderRepository` (shared code)", shared.Files.Single(f => f.Path == "Data/OrderRepository.cs").Why);

        // Each page keeps what only it uses, and points at the group it shares.
        Slice edit = result.Slices.Single(s => s.Title == "Orders / Edit");
        Assert.Equal(["Pages/Orders/Edit.cshtml", "Pages/Orders/Edit.cshtml.cs", "Pages/Orders/_Lines.cshtml", "Services/EditHelper.cs"], edit.Files.Select(f => f.Path).Order(StringComparer.Ordinal));
        Assert.Equal([shared.Id], edit.Uses);
        Assert.Equal([shared.Id], result.Slices.Single(s => s.Title == "Orders / Index").Uses);
        Assert.Empty(shared.Uses);
    }

    [Fact]
    public void AFileProvenMechanicalNeverMakesASharedGroup()
    {
        SliceResult result = Slice([.. OrdersPages, "Services/OrderService.cs"], mechanical: ["Services/OrderService.cs"]);

        Assert.DoesNotContain(result.Slices, s => s.Kind == SliceKind.Shared);
        Assert.Equal(SliceKind.MechanicalOnly, Holding(result, "Services/OrderService.cs").Kind);
    }

    [Fact]
    public void CodeNoChangedPageReachesIsGroupedFromTheFileAtItsTop()
    {
        SliceResult result = Slice(["Reports/ReportBuilder.cs", "Reports/ReportFormatter.cs", "Reports/ReportColumns.cs"]);

        Assert.False(result.FellBack);
        Slice group = Assert.Single(result.Slices);
        Assert.Equal(SliceKind.Group, group.Kind);
        Assert.Equal("ReportBuilder and 2 more", group.Title);
        Assert.Equal("reached from page `Reports/Index`, unchanged", group.Caption);
        Assert.Null(group.Seed);

        // "Nothing uses it" would be false: the builder uses the formatter, and the formatter its columns.
        Assert.Equal("`ReportBuilder` injects `ReportFormatter`", group.Files.Single(f => f.Path == "Reports/ReportFormatter.cs").Why);
        Assert.Equal("`ReportFormatter` uses `ReportColumns`", group.Files.Single(f => f.Path == "Reports/ReportColumns.cs").Why);
        Assert.Equal(1, group.Files.Single(f => f.Path == "Reports/ReportBuilder.cs").OutsideCallers);
    }

    [Fact]
    public void ASingleFileWithNothingBesideItStaysInUnlinkedAndSaysWhatReachesIt()
    {
        SliceResult result = Slice(["Reports/ReportFormatter.cs", "Util/Orphan.cs"]);

        SliceFile used = result.Slices.Single(s => s.Kind == SliceKind.UnlinkedUsed).Files.Single();
        Assert.Equal(("Reports/ReportFormatter.cs", "reached from page `Reports/Index`, unchanged", 1), (used.Path, used.Why, used.OutsideCallers));
        SliceFile unused = result.Slices.Single(s => s.Kind == SliceKind.UnlinkedUnused).Files.Single();
        Assert.Equal(("Util/Orphan.cs", "nothing uses it"), (unused.Path, unused.Why));
    }

    [Fact]
    public void AClassNothingNamesIsReadWithTheOneSliceItIsAbout()
    {
        // A mapping profile is found by convention: nothing names it. It only uses the Edit page's helper.
        SliceResult result = Slice([.. OrdersPages, "Services/EditHelper.cs", "Mapping/EditProfile.cs"]);

        SliceFile profile = result.Slices.Single(s => s.Title == "Orders / Edit").Files.Single(f => f.Path == "Mapping/EditProfile.cs");
        Assert.Equal("`EditProfile` uses `EditHelper`; nothing else uses it", profile.Why);
        Assert.DoesNotContain(result.Slices, s => s.Kind is SliceKind.UnlinkedUnused or SliceKind.UnlinkedUsed);
    }

    [Fact]
    public void PagesThatChangedOnlyThemselvesAreReadTogetherByFolder()
    {
        SliceResult result = Slice(["Pages/Orders/Index.cshtml", "Pages/Orders/Details.cshtml", "Pages/Orders/Print.cshtml", "Pages/Reports/Index.cshtml"]);

        Slice orders = Holding(result, "Pages/Orders/Details.cshtml");
        Assert.Equal((SliceKind.Feature, "Orders · 3 pages", "Pages/Orders", SeedKind.RazorPage), (orders.Kind, orders.Title, orders.SeedPath, orders.Seed));
        Assert.Equal(["Pages/Orders/Details.cshtml", "Pages/Orders/Index.cshtml", "Pages/Orders/Print.cshtml"], orders.Files.Select(f => f.Path));
        Assert.Equal("page `Orders/Print`", orders.Files[2].Why);

        // A page alone in its folder keeps its own slice.
        Assert.Equal("Reports / Index", Holding(result, "Pages/Reports/Index.cshtml").Title);
        Assert.Equal(2, result.Slices.Count);
    }

    [Fact]
    public void WhatOnlyThosePagesShareIsReadWithThem()
    {
        // Index and Edit changed nothing but themselves, and both use the changed service: one slice, not three.
        SliceResult result = Slice(["Pages/Orders/Index.cshtml.cs", "Pages/Orders/Edit.cshtml.cs", "Services/OrderService.cs", "tests/App.Tests/OrderServiceTests.cs"]);

        Slice orders = Assert.Single(result.Slices);
        Assert.Equal("Orders · 2 pages", orders.Title);
        Assert.Equal(["Services/OrderService.cs", "Pages/Orders/Edit.cshtml.cs", "Pages/Orders/Index.cshtml.cs", "tests/App.Tests/OrderServiceTests.cs"], orders.Files.Select(f => f.Path));
        Assert.Equal("used by Orders / Edit and Orders / Index", orders.Files[0].Why);
    }

    [Fact]
    public void APageWithMoreThanItsOwnFilesOrALotToReadKeepsItsOwnSlice()
    {
        // Edit brings its partial; with the limit at 4 lines, Details (5 lines) is too much to fold in with Print.
        SliceResult result = Slice(["Pages/Orders/Edit.cshtml", "Pages/Orders/_Lines.cshtml", "Pages/Orders/Details.cshtml", "Pages/Orders/Print.cshtml"], new SlicerOptions { ThinPageLines = 4 });

        Assert.Equal(["Orders / Details", "Orders / Edit", "Orders / Print"], result.Slices.Select(s => s.Title));
    }

    [Fact]
    public void WhatIsNotLinkedCodeGetsAGroupThatSaysWhatItIs()
    {
        SliceResult result = Slice([
            "Pages/Orders/Index.cshtml", "Pages/Shared/_Layout.cshtml", "wwwroot/js/site.js", "Program.cs", "wwwroot/css/theme.scss",
            "docs/guide.md", "App.csproj", "appsettings.json", "infra/main.bicep", ".github/workflows/build.yml", "assets/logo.png",
        ]);

        Assert.DoesNotContain(result.Slices, s => s.Kind is SliceKind.UnlinkedUnused or SliceKind.UnlinkedUsed);
        Dictionary<string, List<string>> groups = result.Slices.Where(s => s.Kind == SliceKind.Supporting).ToDictionary(s => s.Title, s => s.Files.Select(f => f.Path).Order(StringComparer.Ordinal).ToList());
        Assert.Equal(["Site-wide and startup", "Styles", "Build and config", "Infrastructure and pipelines", "Docs", "Other files"], result.Slices.Where(s => s.Kind == SliceKind.Supporting).Select(s => s.Title));
        Assert.Equal(["Pages/Shared/_Layout.cshtml", "Program.cs", "wwwroot/js/site.js"], groups["Site-wide and startup"]);
        Assert.Equal(["wwwroot/css/theme.scss"], groups["Styles"]);
        Assert.Equal(["App.csproj", "appsettings.json"], groups["Build and config"]);
        Assert.Equal([".github/workflows/build.yml", "infra/main.bicep"], groups["Infrastructure and pipelines"]);
        Assert.Equal(["docs/guide.md"], groups["Docs"]);
        Assert.Equal(["assets/logo.png"], groups["Other files"]);

        Slice site = result.Slices.Single(s => s.Title == "Site-wide and startup");
        Assert.Equal("`_Layout.cshtml` loads `site.js`: site-wide", site.Files.Single(f => f.Path == "wwwroot/js/site.js").Why);
        Assert.Equal("the layout of 6 views: site-wide", site.Files.Single(f => f.Path == "Pages/Shared/_Layout.cshtml").Why);
        Assert.Equal("not read for links (.png)", result.Slices.Single(s => s.Title == "Other files").Files.Single().Why);
    }

    [Fact]
    public void ALayoutIsNeverTakenByAPageEvenWhenThePagesScriptSelectsAnIdItDeclares()
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(new (string Path, string Text)[]
        {
            ("Pages/Shared/_Layout.cshtml", "<html><body><span id=\"inboxBadge\"></span>@RenderBody()</body></html>"),
            ("Pages/_ViewStart.cshtml", "@{ Layout = \"_Layout\"; }"),
            ("Pages/Inbox/Index.cshtml", "@page\n<h1>Inbox</h1>\n<script src=\"~/js/inbox.js\"></script>"),
            ("wwwroot/js/inbox.js", "document.getElementById('inboxBadge').textContent = '3';"),
        }.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));
        static ChangedFileFacts Changed(string path) => new(path, FileChangeKind.Modified, new HashSet<int> { 1 }, 5, false, 5);
        List<ChangedFileFacts> facts = [Changed("Pages/Shared/_Layout.cshtml"), Changed("Pages/Inbox/Index.cshtml"), Changed("wwwroot/js/inbox.js")];

        SliceResult result = Slicer.Slice(graph, facts);

        Assert.Equal(["Pages/Inbox/Index.cshtml", "wwwroot/js/inbox.js"], result.Slices.Single(s => s.Kind == SliceKind.Feature).Files.Select(f => f.Path));
        Assert.Equal("Site-wide and startup", Holding(result, "Pages/Shared/_Layout.cshtml").Title);
    }

    [Fact]
    public void StartupSaysWhichSliceEachRegistrationItChangedBelongsWith()
    {
        SliceResult result = Slice([.. OrdersPages, "Services/OrderService.cs", "Program.cs"]);

        Assert.Equal("app startup; registers `OrderService`", Holding(result, "Program.cs").Files.Single().Why);
    }

    [Fact]
    public void ATestJoinsTheOneSliceOfWhatItTests()
    {
        SliceResult result = Slice([.. OrdersPages, "Services/OrderService.cs", "tests/App.Tests/OrderServiceTests.cs", "tests/App.Tests/EditPageTests.cs", "tests/App.Tests/TestFactory.cs"]);

        // Named for the service, which is shared: read with it, once.
        Slice shared = Holding(result, "Services/OrderService.cs");
        Assert.Equal("`OrderServiceTests` tests `OrderService` (constructs it)", shared.Files.Single(f => f.Path == "tests/App.Tests/OrderServiceTests.cs").Why);
        Assert.Equal("OrderService", shared.Title);

        // An integration test belongs with the page it requests, and its helper follows it.
        Slice edit = result.Slices.Single(s => s.Title == "Orders / Edit");
        Assert.Equal("`EditPageTests` tests page `Orders/Edit` (requests it)", edit.Files.Single(f => f.Path == "tests/App.Tests/EditPageTests.cs").Why);
        Assert.Equal("`EditPageTests` injects `TestFactory`", edit.Files.Single(f => f.Path == "tests/App.Tests/TestFactory.cs").Why);
    }

    [Fact]
    public void ATestSpreadOverSeveralSlicesIsSharedBetweenThemNotCopiedIntoEach()
    {
        SliceResult result = Slice([.. OrdersPages, "tests/App.Tests/OrdersJourneyTests.cs"]);

        Slice journey = Holding(result, "tests/App.Tests/OrdersJourneyTests.cs");
        Assert.Equal((SliceKind.Shared, "OrdersJourneyTests", "used by Orders / Edit and Orders / Index"), (journey.Kind, journey.Title, journey.Caption));
        Assert.All(result.Slices.Where(s => s.Kind == SliceKind.Feature), s => Assert.Equal([journey.Id], s.Uses));
    }

    [Fact]
    public void ATestOfCodeThatDidNotChangeSaysSoUnderOtherTests()
    {
        SliceResult result = Slice(["Pages/Orders/Details.cshtml", "tests/App.Tests/OrderServiceTests.cs"]);

        Slice tests = result.Slices.Single(s => s.Kind == SliceKind.Supporting);
        Assert.Equal(("Other tests", "tests and test helpers not tied to code in this change"), (tests.Title, tests.Caption));
        Assert.Equal("`OrderServiceTests` tests `OrderService` (constructs it), which did not change", tests.Files.Single().Why);
    }

    [Fact]
    public void OnlyAChangeWithNoCodeFallsBackToTheFileList()
    {
        SliceResult docs = Slice(["docs/guide.md", "App.csproj"]);
        Assert.True(docs.FellBack);
        Assert.Contains("file list", docs.FallbackReason, StringComparison.Ordinal);

        // Deletions are always worth their slice, even with nothing else to group.
        SliceResult removed = Slice([], deleted: ["Services/Legacy.cs"]);
        Assert.False(removed.FellBack);
        Assert.Equal(SliceKind.Deleted, Assert.Single(removed.Slices).Kind);
    }

    [Fact]
    public void SliceIdsAreStableAndSayWhatTheSliceIs()
    {
        SliceResult first = Slice([.. OrdersPages, "Services/OrderService.cs", "Reports/ReportBuilder.cs", "Reports/ReportFormatter.cs", "docs/guide.md"]);
        SliceResult second = Slice([.. OrdersPages, "Services/OrderService.cs", "Reports/ReportBuilder.cs", "Reports/ReportFormatter.cs", "docs/guide.md"]);

        Assert.Equal(first.Slices.Select(s => s.Id), second.Slices.Select(s => s.Id));
        Assert.Equal(Domain.Slice.IdFor(SliceKind.Shared, "Services/OrderService.cs"), first.Slices.Single(s => s.Kind == SliceKind.Shared).Id);
        Assert.Equal(Domain.Slice.IdFor(SliceKind.Group, "Reports/ReportBuilder.cs"), first.Slices.Single(s => s.Kind == SliceKind.Group).Id);
        Assert.Equal(Domain.Slice.IdFor(SliceKind.Supporting, "docs"), first.Slices.Single(s => s.Kind == SliceKind.Supporting).Id);

        // Entry points, then code with none, then what is shared, then the rest.
        Assert.Equal([SliceKind.Feature, SliceKind.Feature, SliceKind.Group, SliceKind.Shared, SliceKind.Supporting], first.Slices.Select(s => s.Kind));
    }

    // ---------------------------------------------------------------- sections

    private static readonly (string Path, string Text)[] Controllers =
    [
        ("Controllers/WebhooksController.cs", """
            using App.Services;
            namespace App.Controllers;
            public class WebhooksController(SmsInbox sms, MailInbox mail, AuditLog audit) : ControllerBase
            {
                [HttpPost("sms")]
                public IActionResult Sms() { sms.Receive(); audit.Write(); return Ok(); }

                [HttpPost("mail")]
                public IActionResult Mail() { mail.Receive(); audit.Write(); return Ok(); }

                private void Helper() { }
            }
            """),
        ("Services/SmsInbox.cs", "namespace App.Services; public sealed class SmsInbox(SmsParser parser) { public void Receive() { } }"),
        ("Services/SmsParser.cs", "namespace App.Services; public sealed class SmsParser { }"),
        ("Services/MailInbox.cs", "namespace App.Services; public sealed class MailInbox { public void Receive() { } }"),
        ("Services/AuditLog.cs", "namespace App.Services; public sealed class AuditLog { public void Write() { } }"),
    ];

    [Fact]
    public void ALargeControllerSliceIsSplitByActionAndWhatSeveralActionsUseStaysWithTheController()
    {
        LinkGraph graph = LinkResolver.Build(RepositoryIndex.Build(Controllers.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));
        List<ChangedFileFacts> facts = Controllers.Select(f => new ChangedFileFacts(f.Path, FileChangeKind.Modified, new HashSet<int> { 1 }, 5, false, 5)).ToList();

        Slice slice = Assert.Single(Slicer.Slice(graph, facts, new SlicerOptions { SectionFiles = 3 }).Slices);

        Assert.Equal(["Controller", "Mail", "Sms"], slice.Sections);
        Dictionary<string, string> sections = slice.Files.ToDictionary(f => Path.GetFileNameWithoutExtension(f.Path), f => f.Section);
        Assert.Equal("Controller", sections["WebhooksController"]);
        Assert.Equal("Sms", sections["SmsInbox"]);
        Assert.Equal("Sms", sections["SmsParser"]);
        Assert.Equal("Mail", sections["MailInbox"]);
        Assert.Equal("Controller", sections["AuditLog"]);

        // Small enough to read in one go: no sections.
        Assert.Empty(Assert.Single(Slicer.Slice(graph, facts).Slices).Sections);
    }
}
