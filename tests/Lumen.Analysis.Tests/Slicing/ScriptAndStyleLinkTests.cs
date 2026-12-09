using Lumen.Roslyn.Slicing;

namespace Lumen.Analysis.Tests.Slicing;

/// <summary>Front-end links: script modules, stylesheets and the build configs that tie sources to outputs, with near-misses.</summary>
public sealed class ScriptAndStyleLinkTests
{
    private static LinkGraph Graph(params (string Path, string Text)[] files) =>
        LinkResolver.Build(RepositoryIndex.Build(files.Select(f => new KeyValuePair<string, string>(f.Path, f.Text))));

    private static Link Single(LinkGraph graph, string from, string to, EdgeKind? kind = null) =>
        Assert.Single(graph.From(from), l => l.To == to && (kind is null || l.Kind == kind));

    // ---------------------------------------------------------------- module imports

    [Fact]
    public void EveryImportShapeWithARelativePathLinks()
    {
        LinkGraph graph = Graph(
            ("wwwroot/js/pages/contacts-detail.js", """
                import { initComposer } from '../features/message-composer.js';
                import {
                    createHub,
                    closeHub,
                } from "../features/signalr-adapter.js";
                import '../features/side-effect.js';
                export { initFlash } from '../features/flash.js';
                const voice = () => import('../features/voice-recorder.js');
                const legacy = require('../features/legacy');
                """),
            ("wwwroot/js/features/message-composer.js", "export function initComposer() {}"),
            ("wwwroot/js/features/signalr-adapter.js", "export function createHub() {}"),
            ("wwwroot/js/features/side-effect.js", "//"),
            ("wwwroot/js/features/flash.js", "export function initFlash() {}"),
            ("wwwroot/js/features/voice-recorder.js", "//"),
            ("wwwroot/js/features/legacy.js", "module.exports = {};"));

        string from = "wwwroot/js/pages/contacts-detail.js";
        Link link = Single(graph, from, "wwwroot/js/features/message-composer.js");
        Assert.Equal((EdgeKind.Imports, "`contacts-detail.js` imports `message-composer.js`", 1), (link.Kind, link.Reason, link.Line));
        Assert.True(link.MakesMembership);
        Assert.Equal(5, Single(graph, from, "wwwroot/js/features/signalr-adapter.js").Line);
        Single(graph, from, "wwwroot/js/features/side-effect.js", EdgeKind.Imports);
        Single(graph, from, "wwwroot/js/features/flash.js", EdgeKind.Imports);
        Single(graph, from, "wwwroot/js/features/voice-recorder.js", EdgeKind.Imports);
        Single(graph, from, "wwwroot/js/features/legacy.js", EdgeKind.Imports);
    }

    [Fact]
    public void ImportsWithoutAnExtensionTryJsThenIndexAndRootPathsResolveUnderWwwroot()
    {
        LinkGraph graph = Graph(
            ("src/Web/wwwroot/js/app.js", "import a from './util';\nimport b from './widgets/';\nimport c from '/js/shared/money.js';\n"),
            ("src/Web/wwwroot/js/util.js", "//"),
            ("src/Web/wwwroot/js/widgets/index.js", "//"),
            ("src/Web/wwwroot/js/shared/money.js", "//"));

        Assert.Equal(
            ["src/Web/wwwroot/js/shared/money.js", "src/Web/wwwroot/js/util.js", "src/Web/wwwroot/js/widgets/index.js"],
            graph.From("src/Web/wwwroot/js/app.js").Where(l => l.Kind == EdgeKind.Imports).Select(l => l.To).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void BarePackagesCommentsUrlsTemplatesAndMissingFilesDoNotLink()
    {
        LinkGraph graph = Graph(
            ("wwwroot/js/app.js", """
                import $ from 'jquery';
                import { Chart } from 'chart.js/auto';
                // import { old } from './old.js';
                /* import './older.js'; */
                const label = 'Moved from "Inbox"';
                import x from 'https://cdn.example.com/x.js';
                const page = await import(`./pages/${name}.js`);
                import missing from './missing.js';
                """),
            ("wwwroot/js/old.js", "//"),
            ("wwwroot/js/older.js", "//"),
            ("wwwroot/js/pages/a.js", "//"));

        Assert.DoesNotContain(graph.From("wwwroot/js/app.js"), l => l.Kind == EdgeKind.Imports);
    }

    [Fact]
    public void AnImportedModulesAjaxAndIdsResolveAgainstThePageLoadingItsImporter()
    {
        LinkGraph graph = Graph(
            ("Pages/Contacts/Detail.cshtml", "@page\n<form id=\"composer\"></form>\n<script type=\"module\" src=\"~/js/pages/contacts-detail.js\"></script>\n"),
            ("Pages/Contacts/Detail.cshtml.cs", "namespace Crm.Pages.Contacts; public class DetailModel : PageModel { public void OnPostSendAsync() { } }"),
            ("Pages/Other/Index.cshtml", "@page\n<form id=\"composer\"></form>\n"),
            ("wwwroot/js/pages/contacts-detail.js", "import { init } from '../features/composer.js';\ninit();\n"),
            ("wwwroot/js/features/composer.js", "export function init() { $.post('?handler=Send'); $('#composer').show(); }\n"));

        Link ajax = Single(graph, "wwwroot/js/features/composer.js", "Pages/Contacts/Detail.cshtml.cs::DetailModel.OnPostSendAsync");
        Assert.Equal(EdgeKind.Ajax, ajax.Kind);
        Link id = Single(graph, "wwwroot/js/features/composer.js", "Pages/Contacts/Detail.cshtml", EdgeKind.IdSelector);
        Assert.Contains("which loads it", id.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(graph.From("wwwroot/js/features/composer.js"), l => l.To.StartsWith("Pages/Other", StringComparison.Ordinal) && l.MakesMembership);
    }

    [Fact]
    public void ImportCyclesTerminate()
    {
        LinkGraph graph = Graph(
            ("Pages/Index.cshtml", "@page\n<script type=\"module\" src=\"~/js/a.js\"></script>\n"),
            ("wwwroot/js/a.js", "import './b.js';\n"),
            ("wwwroot/js/b.js", "import './a.js';\n$.get('?handler=Nope');\n"));

        Single(graph, "wwwroot/js/a.js", "wwwroot/js/b.js", EdgeKind.Imports);
        Single(graph, "wwwroot/js/b.js", "wwwroot/js/a.js", EdgeKind.Imports);
    }

    // ---------------------------------------------------------------- id selectors

    [Fact]
    public void IdsInVanillaDomCallsCompoundSelectorsTraversalsAndDelegatesAreRead()
    {
        ScriptFile script = MarkupReaders.ReadScript("wwwroot/js/a.js", """
            var editor = document.getElementById('editor');
            document.querySelector('#composer [data-send]').focus();
            $('#order-form input, #order-total').val();
            $form.find('#line-qty').closest('#lines');
            $(document).on('click', '#save-order', save);
            jQuery("#add").show();
            """);

        Assert.Equal(
            ["editor", "composer", "order-form", "order-total", "line-qty", "lines", "save-order", "add"],
            script.IdSelectors.Select(i => i.Value));
    }

    [Fact]
    public void HashesThatAreNotIdSelectorsAreNotRead()
    {
        ScriptFile script = MarkupReaders.ReadScript("wwwroot/js/a.js", """
            $('#' + id).show();
            $('a[href="#top"]').on('click', go);
            if (location.hash === '#tab-notes') { }
            $el.css('color', '#ffcc00');
            $.get('/orders#lines');
            var t = $(`#${name}`);
            """);

        Assert.Empty(script.IdSelectors);
    }

    [Fact]
    public void AGetElementByIdDeclaredInOneViewLinksTheScriptToIt()
    {
        LinkGraph graph = Graph(
            ("Pages/Contacts/Detail.cshtml", "@page\n<div id=\"editor\"></div>\n"),
            ("wwwroot/js/features/composer.js", "export function init() { var e = document.getElementById('editor'); }\n"));

        Assert.Equal(EdgeKind.IdSelector, Single(graph, "wwwroot/js/features/composer.js", "Pages/Contacts/Detail.cshtml").Kind);
    }

    [Fact]
    public void AScriptSeveralPagesLoadOnlySuggestsThePageDeclaringAnId()
    {
        // conversations.js runs on both pages and guards each one's markup; #inbox-list is only on Conversations/Index.
        LinkGraph graph = Graph(
            ("Pages/Contacts/Detail.cshtml", "@page\n<div id=\"stream\"></div>\n<script src=\"~/js/conversations.js\"></script>\n"),
            ("Pages/Conversations/Index.cshtml", "@page\n<div id=\"inbox-list\"></div><div id=\"stream\"></div>\n<script src=\"~/js/conversations.js\"></script>\n"),
            ("Pages/Shared/_Composer.cshtml", "<form id=\"reply-form\"></form>\n"),
            ("wwwroot/js/conversations.js", "var list = document.getElementById('inbox-list');\nvar s = $('#stream');\n$('#reply-form').submit();\n"));

        IReadOnlyList<Link> links = graph.From("wwwroot/js/conversations.js");
        Link inbox = Assert.Single(links, l => l.To == "Pages/Conversations/Index.cshtml" && l.Line == 1);
        Assert.Equal((EdgeKind.Possible, "`conversations.js` selects `#inbox-list`, declared in page `Conversations/Index`, one of the 2 pages loading it"), (inbox.Kind, inbox.Reason));
        Assert.All(links.Where(l => l.Line == 2), l => Assert.False(l.MakesMembership));

        // A partial is not another page: it still joins.
        Assert.Equal(EdgeKind.IdSelector, Single(graph, "wwwroot/js/conversations.js", "Pages/Shared/_Composer.cshtml").Kind);
    }

    [Fact]
    public void AnIdOnlyAPageThatDoesNotLoadTheScriptDeclaresIsAPossibleLink()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page\n<script src=\"~/js/orders.js\"></script>\n"),
            ("Pages/Orders/Index.cshtml", "@page\n<table id=\"orders-grid\"></table>\n"),
            ("wwwroot/js/orders.js", "if (document.getElementById('orders-grid')) { }\n"));

        Link link = Single(graph, "wwwroot/js/orders.js", "Pages/Orders/Index.cshtml");
        Assert.Equal((EdgeKind.Possible, "`orders.js` selects `#orders-grid`, declared in page `Orders/Index`, which doesn't load it"), (link.Kind, link.Reason));
    }

    // ---------------------------------------------------------------- URLs built at run time

    [Fact]
    public void AConcatenatedOrTemplatedUrlIsNeverALiteral()
    {
        ScriptFile script = MarkupReaders.ReadScript("wwwroot/js/a.js", """
            $.getJSON('/Orders/' + ordersSection + '?handler=Summary');
            fetch(`/Orders/Edit/${id}?handler=Lines`);
            $.post(base + '?handler=Save');
            $.get('/Orders/Index?handler=Rows');
            """);

        Assert.Equal(["/Orders/Index?handler=Rows"], script.AjaxUrls.Select(u => u.Value));
        Assert.Equal(["/Orders/*?handler=Summary", "/Orders/Edit/*?handler=Lines", "*?handler=Save"], script.BuiltUrls.Select(u => u.Value));
        Assert.Empty(script.LooseAjax);
        Assert.Equal(["fetch", "$.ajax"], MarkupReaders.ReadScript("a.js", "fetch(draftUrl, { method: 'POST' });\n$.ajax({ url: $form.data('url') });\n").LooseAjax.Select(u => u.Value));
    }

    [Fact]
    public void ABuiltUrlSuggestsTheHandlersItCouldReachButNeverMakesMembership()
    {
        LinkGraph graph = Graph(
            ("Areas/Admin/Pages/Dashboard.cshtml", "@page\n<script src=\"~/js/dashboard.js\"></script>\n"),
            ("Pages/Orders/Index.cshtml", "@page\n"),
            ("Pages/Orders/Index.cshtml.cs", "namespace Shop.Pages.Orders; public class IndexModel : PageModel { public void OnGet() { } }"),
            ("Pages/Orders/BulkEdit.cshtml", "@page\n"),
            ("Pages/Orders/BulkEdit.cshtml.cs", "namespace Shop.Pages.Orders; public class BulkEditModel : PageModel { public void OnGetSummaryAsync() { } }"),
            ("Pages/Invoices/Index.cshtml", "@page\n"),
            ("Pages/Invoices/Index.cshtml.cs", "namespace Shop.Pages.Invoices; public class IndexModel : PageModel { public void OnGetSummary() { } }"),
            ("wwwroot/js/dashboard.js", "$.getJSON('/Orders/' + ordersSection + '?handler=Summary');\n"));

        // Before: the literal '/Orders/' resolved to the Orders/Index page and made membership.
        Link link = Assert.Single(graph.From("wwwroot/js/dashboard.js"));
        Assert.Equal(
            (EdgeKind.Possible, "Pages/Orders/BulkEdit.cshtml.cs::BulkEditModel.OnGetSummaryAsync", "`dashboard.js` calls `/Orders/*?handler=Summary`, built at run time: could be `BulkEditModel.OnGetSummaryAsync`"),
            (link.Kind, link.To, link.Reason));
    }

    [Fact]
    public void ABuiltUrlWithNoPagePartPrefersThePagesLoadingTheScript()
    {
        IEnumerable<(string, string)> pages = Enumerable.Range(0, 5).SelectMany(i => new[]
        {
            ($"Pages/P{i}/Index.cshtml", i == 0 ? "@page\n<script src=\"~/js/p.js\"></script>\n" : "@page\n"),
            ($"Pages/P{i}/Index.cshtml.cs", $"namespace Shop.Pages.P{i}; public class IndexModel : PageModel {{ public void OnPostSave() {{ }} }}"),
        });
        LinkGraph graph = Graph([.. pages, ("wwwroot/js/p.js", "$.post(url + '?handler=Save');\n"), ("wwwroot/js/q.js", "$.post(url + '?handler=Save');\n")]);

        Assert.Equal("Pages/P0/Index.cshtml.cs::IndexModel.OnPostSave", Assert.Single(graph.From("wwwroot/js/p.js")).To);

        // Loaded by no page, five pages have a Save handler: one note.
        Link note = Assert.Single(graph.From("wwwroot/js/q.js"));
        Assert.Equal((EdgeKind.Possible, "", "`q.js` calls a URL built at run time (`*?handler=Save`, line 1)"), (note.Kind, note.To, note.Reason));
    }

    // ---------------------------------------------------------------- globals and plugins

    [Fact]
    public void ANamespaceMemberOrPluginOneScriptDefinesLinksItsUsers()
    {
        LinkGraph graph = Graph(
            ("wwwroot/js/partials/order-lines.js", "window.Shop = window.Shop || {};\n(function ($, Shop) {\n    Shop.OrderLines = { render: render };\n})(jQuery, Shop);\n"),
            ("wwwroot/js/plugins/bulk-select.js", "$.fn.bulkSelect = function (options) { return this; };\n"),
            ("wwwroot/js/pages/orders-edit.js", "Shop.OrderLines.render(lines);\n$('#t').bulkSelect({});\nShop.OrderLines.recalculate();\n"));

        Link lines = Single(graph, "wwwroot/js/pages/orders-edit.js", "wwwroot/js/partials/order-lines.js");
        Assert.Equal((EdgeKind.UsesGlobal, "`orders-edit.js` uses `Shop.OrderLines`, defined in `order-lines.js`", 1, true), (lines.Kind, lines.Reason, lines.Line, lines.MakesMembership));
        Assert.Equal("`orders-edit.js` uses jQuery plugin `bulkSelect`, defined in `bulk-select.js`", Single(graph, "wwwroot/js/pages/orders-edit.js", "wwwroot/js/plugins/bulk-select.js").Reason);
        Assert.DoesNotContain(graph.From("wwwroot/js/partials/order-lines.js"), l => l.Kind == EdgeKind.UsesGlobal);
    }

    [Fact]
    public void AHelperALayoutLoadsIsSiteWideAndNeverMakesMembership()
    {
        LinkGraph graph = Graph(
            ("Pages/Shared/_Layout.cshtml", "<script src=\"~/js/site.js\"></script>\n<script type=\"module\" src=\"~/js/layout.js\"></script>\n"),
            ("wwwroot/js/site.js", "window.Shop = window.Shop || {};\nShop.toast = function (m) { };\nShop.formatMoney = function (v) { };\n"),
            ("wwwroot/js/layout.js", "import './features/dialogs.js';\n"),
            ("wwwroot/js/features/dialogs.js", "window.App = window.App || {};\nApp.dialogs = { open: open };\n"),
            ("wwwroot/js/pages/orders-edit.js", "Shop.toast('saved');\nShop.formatMoney(1);\nApp.dialogs.open();\n"));

        Link toast = Single(graph, "wwwroot/js/pages/orders-edit.js", "wwwroot/js/site.js");
        Assert.Equal((EdgeKind.SiteWide, "`orders-edit.js` uses `Shop.toast`, defined in site-wide `site.js`", false), (toast.Kind, toast.Reason, toast.MakesMembership));
        Assert.Equal(EdgeKind.SiteWide, Single(graph, "wwwroot/js/pages/orders-edit.js", "wwwroot/js/features/dialogs.js").Kind);
    }

    [Fact]
    public void BuiltInsSharedNamesMembersAndComparisonsDoNotLink()
    {
        LinkGraph graph = Graph(
            ("wwwroot/js/a.js", "Grid.init = function () { };\nObject.assign = null;\nFoo.prototype.bar = function () { };\nif (Mode.current == 1) { }\n"),
            ("wwwroot/js/b.js", "Grid.init = function () { };\n"),
            ("wwwroot/js/c.js", "Grid.init();\nObject.assign({}, x);\nnew Foo().bar();\nthis.Shop.toast();\n// Report.run();\nMode.current = 2;\n"),
            ("wwwroot/js/d.js", "Report.run = function () { };\nShop.toast = function () { };\n"));

        // Grid.init has two definers: possible links only. Built-ins, prototypes, members and comments: nothing.
        Assert.All(graph.From("wwwroot/js/c.js"), l => Assert.Equal(EdgeKind.Possible, l.Kind));
        Assert.Equal(["wwwroot/js/a.js", "wwwroot/js/b.js"], graph.From("wwwroot/js/c.js").Select(l => l.To).Order(StringComparer.Ordinal));
    }

    // ---------------------------------------------------------------- stylesheets

    [Fact]
    public void SassUseForwardAndImportResolvePartialsIndexFilesAndPlainCss()
    {
        LinkGraph graph = Graph(
            ("Styles/site.scss", """
                @use 'sass:math';
                @use "abstracts/variables" as vars;
                @forward 'abstracts/mixins';
                @import 'components', 'vendor/reset.css';
                @import url("https://fonts.example.com/inter.css");
                @use 'bootstrap/scss/bootstrap';
                // @use 'old';
                /* @import 'older'; */
                .a { color: vars.$brand; }
                """),
            ("Styles/abstracts/_variables.scss", "$brand: #0d6efd;"),
            ("Styles/abstracts/_mixins.scss", "@mixin x {}"),
            ("Styles/components/_index.scss", "@forward 'buttons';"),
            ("Styles/components/_buttons.scss", ".btn {}"),
            ("Styles/vendor/reset.css", "html {}"),
            ("Styles/_old.scss", ""),
            ("Styles/_older.scss", ""));

        List<Link> imports = graph.From("Styles/site.scss").Where(l => l.Kind == EdgeKind.Imports).ToList();
        Assert.Equal(
            ["Styles/abstracts/_mixins.scss", "Styles/abstracts/_variables.scss", "Styles/components/_index.scss", "Styles/vendor/reset.css"],
            imports.Select(l => l.To).Order(StringComparer.Ordinal));
        Assert.Equal("`site.scss` imports `_variables.scss`", imports.Single(l => l.To.EndsWith("_variables.scss", StringComparison.Ordinal)).Reason);
        Assert.All(imports, l => Assert.True(l.MakesMembership));
        Single(graph, "Styles/components/_index.scss", "Styles/components/_buttons.scss", EdgeKind.Imports);
    }

    [Fact]
    public void LessAndCssImportsResolveRelativeAndUnderWwwroot()
    {
        LinkGraph graph = Graph(
            ("Web/wwwroot/css/site.css", "@import url('base.css');\n@import \"/css/theme.css\";\n"),
            ("Web/wwwroot/css/base.css", ""),
            ("Web/wwwroot/css/theme.css", ""),
            ("Web/Styles/site.less", "@import 'mixins';\n@import (reference) 'grid.less';\n"),
            ("Web/Styles/mixins.less", ""),
            ("Web/Styles/grid.less", ""));

        Assert.Equal(["Web/wwwroot/css/base.css", "Web/wwwroot/css/theme.css"], graph.From("Web/wwwroot/css/site.css").Where(l => l.Kind == EdgeKind.Imports).Select(l => l.To).Order(StringComparer.Ordinal));
        Assert.Equal(["Web/Styles/grid.less", "Web/Styles/mixins.less"], graph.From("Web/Styles/site.less").Where(l => l.Kind == EdgeKind.Imports).Select(l => l.To).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ACssBesideItsScssIsCompiledFromIt()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page\n<link rel=\"stylesheet\" href=\"~/css/orders.css\" />\n"),
            ("wwwroot/css/orders.css", ".x{}"),
            ("wwwroot/css/orders.scss", "@use 'variables';\n.x {}"),
            ("wwwroot/css/_variables.scss", "$a: 1;"),
            ("wwwroot/css/other.css", ".y{}"));

        Assert.Equal(EdgeKind.Script, Single(graph, "Pages/Orders/Edit.cshtml", "wwwroot/css/orders.css").Kind);
        Link built = Single(graph, "wwwroot/css/orders.css", "wwwroot/css/orders.scss");
        Assert.Equal((EdgeKind.BuiltFrom, "`orders.css` is compiled from `orders.scss` beside it", true), (built.Kind, built.Reason, built.MakesMembership));
        Single(graph, "wwwroot/css/orders.scss", "wwwroot/css/_variables.scss", EdgeKind.Imports);
        Assert.Empty(graph.From("wwwroot/css/other.css"));
    }

    [Fact]
    public void AStylesheetNotInTheRepositoryResolvesToTheOneSassEntryOfItsName()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page\n<link rel=\"stylesheet\" href=\"~/css/orders.css\" />\n<link rel=\"stylesheet\" href=\"~/css/common.css\" />\n<link rel=\"stylesheet\" href=\"~/css/buttons.css\" />\n"),
            ("Styles/orders.scss", ".x {}"),
            ("Styles/a/common.scss", ""),
            ("Styles/b/common.scss", ""),
            ("Styles/_buttons.scss", ""));

        Assert.Equal(EdgeKind.Script, Single(graph, "Pages/Orders/Edit.cshtml", "Styles/orders.scss").Kind);

        // Two entries named common.scss: unknown which; a partial is never compiled on its own.
        Assert.DoesNotContain(graph.From("Pages/Orders/Edit.cshtml"), l => l.To.Contains("common", StringComparison.Ordinal) || l.To.Contains("buttons", StringComparison.Ordinal));
    }

    [Fact]
    public void BundleAndCompilerConfigsLinkOutputsToTheirSources()
    {
        LinkGraph graph = Graph(
            ("Web/bundleconfig.json", """
                // Configure bundling and minification for the project.
                [
                  {
                    "outputFileName": "wwwroot/js/orders.min.js",
                    // inputs
                    "inputFiles": [ "wwwroot/js/orders/*.js", "!wwwroot/js/orders/skip.js" ],
                  },
                  { "outputFileName": "wwwroot/css/site.min.css", "inputFiles": [ "wwwroot/css/site.css" ] }
                ]
                """),
            ("Web/compilerconfig.json", """[ { "outputFile": "wwwroot/css/site.css", "inputFile": "Styles/site.scss" } ]"""),
            ("Web/Pages/Orders/Edit.cshtml", "@page\n<script src=\"~/js/orders.min.js\"></script>\n"),
            ("Web/wwwroot/js/orders/grid.js", "//"),
            ("Web/wwwroot/js/orders/form.js", "//"),
            ("Web/wwwroot/css/site.css", ""),
            ("Web/Styles/site.scss", ""));

        // orders.min.js isn't checked in: the page loads its sources.
        Assert.Equal(
            ["Web/wwwroot/js/orders/form.js", "Web/wwwroot/js/orders/grid.js"],
            graph.From("Web/Pages/Orders/Edit.cshtml").Where(l => l.Kind == EdgeKind.Script).Select(l => l.To).Order(StringComparer.Ordinal));

        Link css = Single(graph, "Web/wwwroot/css/site.css", "Web/Styles/site.scss");
        Assert.Equal((EdgeKind.BuiltFrom, "`site.css` is built from `site.scss` (`compilerconfig.json`)"), (css.Kind, css.Reason));
        Single(graph, "Web/wwwroot/css/site.min.css", "Web/wwwroot/css/site.css", EdgeKind.BuiltFrom);
        Assert.Contains(graph.From("Web/wwwroot/js/orders.min.js"), l => l.To == "Web/wwwroot/js/orders/grid.js");
    }

    [Fact]
    public void AnUnreadableBuildConfigHasNoLinks()
    {
        LinkGraph graph = Graph(("bundleconfig.json", "{ not json"), ("compilerconfig.json", "{ \"outputFile\": \"a.css\" }"));

        Assert.Empty(graph.All);
    }

    [Fact]
    public void CollocatedScriptsAndScopedStylesBelongToTheirView()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/Edit.cshtml", "@page\n<div id=\"x\"></div>\n"),
            ("Pages/Orders/Edit.cshtml.js", "$.post('?handler=Save');"),
            ("Pages/Orders/Edit.cshtml.cs", "namespace Shop.Pages.Orders; public class EditModel : PageModel { public void OnPostSave() { } }"),
            ("Pages/Orders/Edit.cshtml.css", ".x {}"),
            ("Pages/Shared/_Layout.cshtml", "<html></html>"),
            ("Pages/Shared/_Layout.cshtml.css", ".nav {}"),
            ("Pages/Orders/Details.cshtml.js", "// no Details.cshtml"));

        Link js = Single(graph, "Pages/Orders/Edit.cshtml", "Pages/Orders/Edit.cshtml.js");
        Assert.Equal((EdgeKind.Script, "`Edit.cshtml` has its collocated script in `Edit.cshtml.js`"), (js.Kind, js.Reason));
        Assert.Equal("`Edit.cshtml` has its scoped styles in `Edit.cshtml.css`", Single(graph, "Pages/Orders/Edit.cshtml", "Pages/Orders/Edit.cshtml.css").Reason);
        Assert.Equal(EdgeKind.SiteWide, Single(graph, "Pages/Shared/_Layout.cshtml", "Pages/Shared/_Layout.cshtml.css").Kind);

        // A collocated script's handler URLs resolve against its view's page.
        Single(graph, "Pages/Orders/Edit.cshtml.js", "Pages/Orders/Edit.cshtml.cs::EditModel.OnPostSave", EdgeKind.Ajax);
        Assert.Empty(graph.To("Pages/Orders/Details.cshtml.js"));
    }

    [Fact]
    public void AStyledIdDeclaredInOneViewIsOnlyAPossibleLink()
    {
        LinkGraph graph = Graph(
            ("Pages/Orders/BulkEdit.cshtml", "@page\n<table id=\"bulk-edit-table\"></table><div id=\"grid\"></div>\n"),
            ("Pages/Orders/Index.cshtml", "@page\n<div id=\"grid\"></div>\n"),
            ("wwwroot/css/site.css", """
                #bulk-edit-table tr.selected { background: #fff; }
                #grid,
                .other { border-color: #abcdef; }
                .a { box-shadow: 0 0 1px #face,
                    0 0 2px #cafe; }
                """));

        Link link = Single(graph, "wwwroot/css/site.css", "Pages/Orders/BulkEdit.cshtml");
        Assert.Equal((EdgeKind.Possible, "`site.css` styles `#bulk-edit-table`, declared only in `BulkEdit.cshtml`", 1, false), (link.Kind, link.Reason, link.Line, link.MakesMembership));

        // `#grid` is declared in two views; colours are not ids.
        Assert.Single(graph.From("wwwroot/css/site.css"));
        Assert.Equal(["bulk-edit-table", "grid"], MarkupReaders.ReadStyle("a.css", "#bulk-edit-table tr { color: #fff; }\n#grid,\n.a { box-shadow: 0 0 1px #face,\n 0 0 2px #cafe; }").IdSelectors.Select(i => i.Value));
    }

    [Fact]
    public void MinifiedAndVendoredStylesheetsAreKnownButNotRead()
    {
        RepositoryIndex index = RepositoryIndex.Build(
        [
            new("wwwroot/lib/bootstrap/scss/bootstrap.scss", "@import 'variables';"),
            new("wwwroot/css/site.min.css", "#a{}"),
            new("wwwroot/css/site.css", "#a{}"),
        ]);

        Assert.Equal(["wwwroot/css/site.css"], index.Styles.Keys);
        Assert.Contains("wwwroot/css/site.min.css", index.AllPaths);
    }
}
