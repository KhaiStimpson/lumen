namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportLinkKind
{
    /// <summary>Partial, ViewComponent, TagHelper, PageLink, Handler, Ajax, Script, Bundle, Layout, IdSelector, Class…</summary>
    public string Kind { get; init; } = "";

    public int Resolved { get; init; }

    public int Ambiguous { get; init; }

    public int Unresolved { get; init; }
}
