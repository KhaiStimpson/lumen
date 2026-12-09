using Lumen.Roslyn.Slicing.Links;
using static Lumen.Roslyn.Slicing.Links.BuildOutputLinks;
using static Lumen.Roslyn.Slicing.Links.PageResolution;
using static Lumen.Roslyn.Slicing.Links.ScriptEdges;
using static Lumen.Roslyn.Slicing.Links.ScriptResolution;
using static Lumen.Roslyn.Slicing.Links.StyleEdges;
using static Lumen.Roslyn.Slicing.Links.ViewResolution;
using static Lumen.Roslyn.Slicing.Links.WebFormsEdges;

namespace Lumen.Roslyn.Slicing;

public static partial class LinkResolver
{
    /// <summary>
    /// The resolver's own rules, one question at a time, for the code area's navigation: the
    /// same view, page, tag helper, script and import lookups the graph is built with, so a Ctrl+click goes where the
    /// slicer's link goes. Read-only over the index; slicing never uses it.
    /// </summary>
    internal sealed class Navigator(RepositoryIndex index)
    {
        private Dictionary<string, List<(PageRoute Page, string Member)>>? _handlersByName;

        public RepositoryIndex Index => index;

        public List<PageRoute> Pages { get; } = PageRoutes(index);

        public Names Names { get; } = new(index);

        /// <summary>A view by name or path, as Razor's view engine finds it from <paramref name="from"/>.</summary>
        public string? View(string from, string name) => ResolveView(index, from, name);

        /// <summary>A view component's class and views ("CartSummary").</summary>
        public List<string> ViewComponent(string name) => ResolveViewComponent(index, name);

        /// <summary>The one tag helper class an element name ("currency-input") targets, or null.</summary>
        public TypeInfo? TagHelper(string element) => ResolveTagHelper(index, element);

        /// <summary>Attribute-targeted tag helpers by attribute name, each with the element it requires ("*" for any).</summary>
        public Dictionary<string, List<(string Element, TypeInfo Type)>> AttributeTagHelpers() => Lookups.For(index).AttributeTagHelpers();

        /// <summary>The files a script or stylesheet reference loads: the file, a glob's matches, or a bundle's inputs.</summary>
        public List<string> Scripts(string from, string src) => ResolveScripts(index, from, src);

        /// <summary>True when <paramref name="src"/> names a build output (a bundle, a compiled stylesheet) rather than a file.</summary>
        public bool IsBuildOutput(string src)
        {
            string clean = src.Split('?')[0].TrimStart('~').TrimStart('/');
            return clean.Length > 0 && Lookups.For(index).UnderWwwroot(clean).Count == 0
                && BuildOutputs(index).Any(o => o.Output.EndsWith("wwwroot/" + clean, StringComparison.OrdinalIgnoreCase));
        }

        public string? Import(string from, string spec) => ResolveImport(index, from, spec);

        public PageRoute? Page(string from, string page) => ResolvePage(Pages, from, page);

        public PageRoute? PageOfView(string view) => PageLookup.For(Pages).ByView.GetValueOrDefault(view);

        public PageRoute? PageAtRoute(string route) => PageLookup.For(Pages).ByRoute.GetValueOrDefault(route);

        /// <summary>"path::Type.OnPostSaveAsync" nodes for a handler name on a page model file.</summary>
        public static IEnumerable<string> Handlers(CSharpFile pageModel, string handler) => HandlerMembers(pageModel, handler, verb: null);

        /// <summary>Every page handler by its name ("Summary" → the pages that have one), case-insensitive.</summary>
        public IReadOnlyDictionary<string, List<(PageRoute Page, string Member)>> HandlersByName() => _handlersByName ??= ScriptEdges.HandlersByName(index, Pages);

        public string? StyleImport(StyleFile from, string spec) => ResolveStyleImport(index, from, spec);

        public string? Virtual(string from, string reference) => ResolveVirtual(index, from, reference);

        /// <summary>The <c>_ViewImports.cshtml</c> or <c>_ViewStart.cshtml</c> files that apply to a view, outermost first.</summary>
        public List<string> AppliesTo(string view, string fileName) => Lookups.For(index).AppliesTo(view, fileName);

        public string? PathAt(string path) => Lookups.For(index).PathAt(path);

        /// <summary>"Orders/Edit" for Pages/Orders/Edit.cshtml, with its area.</summary>
        public static string Title(string viewPath) => PageTitle(viewPath);
    }
}
