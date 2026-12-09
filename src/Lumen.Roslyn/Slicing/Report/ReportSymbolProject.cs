namespace Lumen.Roslyn.Slicing.Report;

public sealed record ReportSymbolProject
{
    /// <summary>The project's stand-in ("P3").</summary>
    public string Project { get; init; } = "";

    /// <summary>Plain, Web, Razor, Worker, BlazorWebAssembly, Legacy or Fallback (files under no project).</summary>
    public string Kind { get; init; } = "";

    /// <summary>NetCore, NetStandard, NetFramework or Unknown.</summary>
    public string Framework { get; init; } = "";

    /// <summary>"10.0", "4.8".</summary>
    public string FrameworkVersion { get; init; } = "";

    public int Files { get; init; }

    public int FilesBound { get; init; }

    public int ProjectReferences { get; init; }

    public int PackageReferences { get; init; }

    public int PackagesFound { get; init; }

    public int PackagesMissing { get; init; }

    /// <summary>Packages present only in another version than asked for (that version was used).</summary>
    public int PackagesOtherVersion { get; init; }

    public int Assemblies { get; init; }

    public int AssembliesMissing { get; init; }

    /// <summary>Fallbacks taken, as classes: FrameworkStandIn, PackMissing, NoProject, Other.</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    public ReportResolution All { get; init; } = new();

    public ReportResolution RepositoryNamed { get; init; } = new();

    public long BindMs { get; init; }
}
