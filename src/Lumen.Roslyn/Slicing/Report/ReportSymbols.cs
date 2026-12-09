namespace Lumen.Roslyn.Slicing.Report;

/// <summary>
/// Symbol resolution for the head's code workspace: per project, how identifiers resolved (repository source,
/// framework or package metadata, or nowhere), what was found and missing, and how long it took. Projects are stand-ins
/// ("P3"); kinds and frameworks are fixed words.
/// </summary>
public sealed record ReportSymbols
{
    /// <summary>Ready, NotAvailable (the workspace couldn't be built) or NotLoaded (still loading, or never started).</summary>
    public string Status { get; init; } = "NotLoaded";

    public long BuildMs { get; init; }

    public long ReadMs { get; init; }

    /// <summary>Time to bind every file and count identifiers.</summary>
    public long SurveyMs { get; init; }

    /// <summary>The survey hit its time budget: the counts cover the files bound by then.</summary>
    public bool Sampled { get; init; }

    public int Files { get; init; }

    public int FilesBound { get; init; }

    public int SkippedLargeFiles { get; init; }

    public int Projects { get; init; }

    public int PackagesFound { get; init; }

    public int PackagesMissing { get; init; }

    public double FileBindMedianMs { get; init; }

    public double FileBindP95Ms { get; init; }

    public double FileBindMaxMs { get; init; }

    /// <summary>Every identifier.</summary>
    public ReportResolution All { get; init; } = new();

    /// <summary>Identifiers named like a type or member the repository declares: the feasibility test's measure.</summary>
    public ReportResolution RepositoryNamed { get; init; } = new();

    public IReadOnlyList<ReportSymbolProject> ProjectList { get; init; } = [];

    public IReadOnlyList<ReportSkippedProject> Skipped { get; init; } = [];

    /// <summary>Views, scripts and stylesheets: link resolution and the views' C#.</summary>
    public ReportMarkup Markup { get; init; } = new();
}
