namespace Lumen.Roslyn.Slicing.Report;

/// <summary>How scripts get loaded: links by where the script tag is.</summary>
public sealed record ReportScriptLoading
{
    public int Scripts { get; init; }

    public int Vendored { get; init; }

    public int LoadedByNothing { get; init; }

    public int TagInPage { get; init; }

    public int TagInPartial { get; init; }

    public int TagInOtherView { get; init; }

    public int TagInLayout { get; init; }

    /// <summary>Script links through <c>asp-src-include</c> globs.</summary>
    public int SrcInclude { get; init; }

    /// <summary>Script tags after a <c>@section Scripts</c> directive (-1 when the views were not read).</summary>
    public int AfterSectionScripts { get; init; } = -1;

    /// <summary>Views with a <c>@section Scripts</c> directive (-1 when the views were not read).</summary>
    public int ViewsWithSectionScripts { get; init; } = -1;

    public int WrittenByCSharp { get; init; }

    public int TagInWebForms { get; init; }

    public int Stylesheets { get; init; }
}
