namespace Lumen.Roslyn.Slicing;

/// <summary>One script: AJAX URLs, <c>#id</c> selectors and the looser references that only make possible links.</summary>
public sealed record ScriptFile(string Path)
{
    /// <summary>URLs whose handler or page part is a literal ("?handler=Save", "/Orders/Edit?handler=Lines").</summary>
    public IReadOnlyList<MarkupRef> AjaxUrls { get; init; } = [];

    /// <summary>AJAX calls whose URL isn't a resolvable literal (data-url attributes, variables, concatenated pages).</summary>
    public IReadOnlyList<MarkupRef> LooseAjax { get; init; } = [];

    /// <summary>
    /// URLs built from literals and run-time values, as a pattern with <c>*</c> for each value:
    /// <c>'/Orders/' + section + '?handler=Summary'</c> is "/Orders/*?handler=Summary", a template literal the same.
    /// </summary>
    public IReadOnlyList<MarkupRef> BuiltUrls { get; init; } = [];

    public IReadOnlyList<MarkupRef> IdSelectors { get; init; } = [];

    /// <summary>
    /// Relative or root-relative module specifiers: <c>import … from './x.js'</c>, <c>import './x.js'</c>,
    /// <c>export … from</c>, <c>import('./x.js')</c> and <c>require('./x')</c>. Bare package names are left out.
    /// </summary>
    public IReadOnlyList<MarkupRef> Imports { get; init; } = [];

    /// <summary>
    /// Globals the script defines: dotted names under a capitalised namespace (<c>Shop.OrderLines = …</c>,
    /// <c>window.App.orders = …</c>) and jQuery plugins (<c>$.fn.bulkSelect = …</c>, kept as "$.fn.bulkSelect").
    /// </summary>
    public IReadOnlyList<MarkupRef> Defines { get; init; } = [];

    /// <summary>Dotted names under a capitalised namespace it reads or calls, and method calls that could be plugins (".x(").</summary>
    public IReadOnlyList<MarkupRef> Uses { get; init; } = [];

    public bool IsVendored => Path.Contains("/lib/", StringComparison.OrdinalIgnoreCase) || Path.EndsWith(".min.js", StringComparison.OrdinalIgnoreCase);
}
