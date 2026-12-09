namespace Lumen.Roslyn.Symbols;

public enum UsageKind
{
    Definition,
    Reference,
    Implementation,
    Override,
    Derived,
    Base,
    Call,

    /// <summary>A view renders it: a partial, a view component, a layout or a user control.</summary>
    Render,

    /// <summary>A form, link, redirect or AJAX call reaches it: a page handler or a page.</summary>
    Request,

    /// <summary>A view is typed with it (<c>@model</c>) or injects it (<c>@inject</c>).</summary>
    ViewModel,

    /// <summary>An element or attribute in a view uses this tag helper.</summary>
    TagHelper,

    /// <summary>A script or stylesheet selects it: an element id, a class.</summary>
    Selector,

    /// <summary>A view loads it (<c>&lt;script src&gt;</c>, <c>&lt;link href&gt;</c>) or a script or stylesheet imports it.</summary>
    Load,

    /// <summary>Another markup reference: a <c>class="…"</c> attribute, a page link, a code-behind or master page.</summary>
    Markup,
}
