namespace Lumen.Code.Slicing;

/// <summary>Why one node links to another. Only some kinds make slice membership; the rest are shown, never merged.</summary>
public enum EdgeKind
{
    PageModel,
    Injects,
    References,
    DbSet,
    Partial,
    ViewComponent,
    TagHelper,
    Script,
    Ajax,
    IdSelector,
    Tests,
    Implements,

    /// <summary>A page links to another page (asp-page, RedirectToPage, Url.Page): shown, never merges slices.</summary>
    PageLink,

    /// <summary>Ambiguous or loose: two implementations, IEnumerable&lt;T&gt;, data-url, a URL built at run time.</summary>
    Possible,

    /// <summary>A script loaded by a layout: site-wide, never joins a page slice.</summary>
    SiteWide,

    /// <summary>
    /// A view's layout, <c>_ViewStart</c> or <c>_ViewImports</c> (a WebForms page's master page): site-wide, shown, never
    /// joins a page slice. It tells the slicer who uses a changed layout.
    /// </summary>
    Layout,

    /// <summary>
    /// A script or stylesheet imports another by path: <c>import … from './x.js'</c>, <c>import()</c>, <c>require</c>,
    /// <c>@use</c>, <c>@forward</c>, <c>@import</c>.
    /// </summary>
    Imports,

    /// <summary>
    /// An output is built from a source: a bundle from its inputs (<c>bundleconfig.json</c>), a <c>.css</c> from the
    /// <c>.scss</c> or <c>.less</c> beside it or named in <c>compilerconfig.json</c>.
    /// </summary>
    BuiltFrom,

    /// <summary>A script uses a namespace member (<c>Shop.OrderLines.render</c>) or jQuery plugin only one other script defines.</summary>
    UsesGlobal,

    /// <summary>TypeScript requests what a C# controller action or minimal API answers, matched by method and route.</summary>
    Endpoint,
}
