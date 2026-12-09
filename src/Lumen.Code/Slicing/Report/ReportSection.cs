namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportSection
{
    /// <summary>The section's pseudonym within its slice ("H2"); "Page" for the page's own files.</summary>
    public string Section { get; init; } = "";

    /// <summary>Page, Controller, OnGet, OnPost, OnPut, OnDelete, OnPatch, Action or Other.</summary>
    public string Kind { get; init; } = "";

    /// <summary>A named handler (OnPostSave) rather than the bare verb (OnPost).</summary>
    public bool Named { get; init; }

    public int Files { get; init; }
}
