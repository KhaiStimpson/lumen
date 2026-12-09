namespace Lumen.Roslyn.Slicing;

/// <summary>
/// One Razor view or page (.cshtml): its directives, what it renders and loads, the pages it links to and the element
/// ids it declares. Read with patterns, not a Razor compiler, so it works on any checkout.
/// </summary>
public sealed record RazorFile(string Path)
{
    /// <summary>Set when the file has an <c>@page</c> directive; empty route means the folder path.</summary>
    public string? PageRoute { get; init; }

    public string? Model { get; init; }

    public string? Layout { get; init; }

    /// <summary>The line of the <c>Layout = "..."</c> assignment, or 0.</summary>
    public int LayoutLine { get; init; }

    /// <summary><c>Layout = null</c>: the view opts out of the layout its <c>_ViewStart</c> would give it.</summary>
    public bool NoLayout { get; init; }

    /// <summary>Calls <c>RenderBody()</c>: a layout, whatever its name (<c>_AuthLayout</c>, <c>_Shell</c>).</summary>
    public bool RendersBody { get; init; }

    public IReadOnlyList<MarkupRef> Partials { get; init; } = [];

    public IReadOnlyList<MarkupRef> ViewComponents { get; init; } = [];

    /// <summary>Element names that could be tag helpers (contain a hyphen and aren't plain HTML).</summary>
    public IReadOnlyList<MarkupRef> Elements { get; init; } = [];

    /// <summary>
    /// Each distinct element and attribute name pair ("input date-picker"), at its first line: what an attribute-targeted
    /// tag helper (<c>[HtmlTargetElement(Attributes = "date-picker")]</c>) matches on.
    /// </summary>
    public IReadOnlyList<MarkupRef> ElementAttributes { get; init; } = [];

    public IReadOnlyList<MarkupRef> Scripts { get; init; } = [];

    /// <summary><c>asp-page</c>, <c>RedirectToPage</c>-style and literal <c>Url.Page("/x")</c> links to other pages.</summary>
    public IReadOnlyList<MarkupRef> PageLinks { get; init; } = [];

    /// <summary><c>Url.Page(...)</c> built from variables: a possible link only.</summary>
    public IReadOnlyList<MarkupRef> DynamicPageLinks { get; init; } = [];

    /// <summary>Handlers named by <c>asp-page-handler</c> or a literal <c>Url.Page(page, "Handler")</c>.</summary>
    public IReadOnlyList<MarkupRef> Handlers { get; init; } = [];

    /// <summary>
    /// The same handlers with the page they post to: the <c>asp-page</c> on the same element or <c>Url.Page</c>'s first
    /// argument; none means the page the view is rendered on.
    /// </summary>
    public IReadOnlyList<HandlerRef> HandlerTargets { get; init; } = [];

    public IReadOnlyList<MarkupRef> Injected { get; init; } = [];

    public IReadOnlyList<MarkupRef> Ids { get; init; } = [];

    /// <summary>Literal URLs in inline scripts (<c>$.post('?handler=X')</c>).</summary>
    public IReadOnlyList<MarkupRef> AjaxUrls { get; init; } = [];

    public bool IsLayout => RendersBody || System.IO.Path.GetFileName(Path).StartsWith("_Layout", StringComparison.OrdinalIgnoreCase);

    public bool IsPartial => System.IO.Path.GetFileName(Path).StartsWith('_') && !IsLayout && !IsViewImports;

    public bool IsViewImports => System.IO.Path.GetFileName(Path) is "_ViewImports.cshtml" or "_ViewStart.cshtml";

    public bool IsViewStart => System.IO.Path.GetFileName(Path) == "_ViewStart.cshtml";

    public IReadOnlyList<string> Usings { get; init; } = [];

    public string? Namespace { get; init; }

    /// <summary>Names the view's C# uses as types (<c>@Icons.Render(…)</c>, <c>new TriageBarModel(…)</c>), each once.</summary>
    public IReadOnlyList<MarkupRef> CodeNames { get; init; } = [];
}
