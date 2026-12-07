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
        var graph = Graph(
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

        var from = "wwwroot/js/pages/contacts-detail.js";
        var link = Single(graph, from, "wwwroot/js/features/message-composer.js");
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
        var graph = Graph(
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
        var graph = Graph(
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
        var graph = Graph(
            ("Pages/Contacts/Detail.cshtml", "@page\n<form id=\"composer\"></form>\n<script type=\"module\" src=\"~/js/pages/contacts-detail.js\"></script>\n"),
            ("Pages/Contacts/Detail.cshtml.cs", "namespace Crm.Pages.Contacts; public class DetailModel : PageModel { public void OnPostSendAsync() { } }"),
            ("Pages/Other/Index.cshtml", "@page\n<form id=\"composer\"></form>\n"),
            ("wwwroot/js/pages/contacts-detail.js", "import { init } from '../features/composer.js';\ninit();\n"),
            ("wwwroot/js/features/composer.js", "export function init() { $.post('?handler=Send'); $('#composer').show(); }\n"));

        var ajax = Single(graph, "wwwroot/js/features/composer.js", "Pages/Contacts/Detail.cshtml.cs::DetailModel.OnPostSendAsync");
        Assert.Equal(EdgeKind.Ajax, ajax.Kind);
        var id = Single(graph, "wwwroot/js/features/composer.js", "Pages/Contacts/Detail.cshtml", EdgeKind.IdSelector);
        Assert.Contains("which loads it", id.Reason, StringComparison.Ordinal);
        Assert.DoesNotContain(graph.From("wwwroot/js/features/composer.js"), l => l.To.StartsWith("Pages/Other", StringComparison.Ordinal) && l.MakesMembership);
    }

    [Fact]
    public void ImportCyclesTerminate()
    {
        var graph = Graph(
            ("Pages/Index.cshtml", "@page\n<script type=\"module\" src=\"~/js/a.js\"></script>\n"),
            ("wwwroot/js/a.js", "import './b.js';\n"),
            ("wwwroot/js/b.js", "import './a.js';\n$.get('?handler=Nope');\n"));

        Single(graph, "wwwroot/js/a.js", "wwwroot/js/b.js", EdgeKind.Imports);
        Single(graph, "wwwroot/js/b.js", "wwwroot/js/a.js", EdgeKind.Imports);
    }
}
