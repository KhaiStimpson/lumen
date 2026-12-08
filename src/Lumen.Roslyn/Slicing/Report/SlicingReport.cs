namespace Lumen.Roslyn.Slicing.Report;

/// <summary>
/// The anonymized slicing report (docs/overhaul.md, "Anonymized slicing report"): the shape of a repository, a change
/// and the slicer's result, with every name replaced by a per-report pseudonym or left out. Only counts, kinds from
/// this code base, allowlisted framework names and pseudonyms ever go in. Serialized by <see cref="SlicingReportWriter"/>.
/// </summary>
public sealed record SlicingReport
{
    public const string FormatName = "kelpie-slicing-report/1";

    public string Format { get; init; } = FormatName;

    /// <summary>The slicer version, e.g. "slicer/3".</summary>
    public string Slicer { get; init; } = "";

    /// <summary>PullRequest or LocalBranch: the kind of review, never which one.</summary>
    public string Target { get; init; } = "";

    /// <summary>A few plain lines a reader can audit at a glance; built only from the numbers below.</summary>
    public IReadOnlyList<string> Summary { get; init; } = [];

    public ReportOutcome Outcome { get; init; } = new();

    public ReportTimings Timings { get; init; } = new();

    public ReportChange Change { get; init; } = new();

    public ReportRepository Repository { get; init; } = new();

    public ReportConventions Conventions { get; init; } = new();

    public ReportLinks Links { get; init; } = new();

    public ReportDiagnostics Diagnostics { get; init; } = new();

    public IReadOnlyList<ReportSlice> Slices { get; init; } = [];

    /// <summary>Links among changed files, file to file, by kind.</summary>
    public IReadOnlyList<ReportEdge> Edges { get; init; } = [];

    /// <summary>How well symbols resolved in the code workspace (docs/code-area.md, part 2).</summary>
    public ReportSymbols Symbols { get; init; } = new();
}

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

    /// <summary>Views, scripts and stylesheets: link resolution and the views' C# (docs/code-area.md, part 5).</summary>
    public ReportMarkup Markup { get; init; } = new();
}

/// <summary>
/// Markup navigation figures: how many views got a C# projection, scripts parsed, and per link kind how many links
/// resolved to one target (or one answer), several (ambiguous: none shown, or several definitions) or none. Kinds are
/// fixed words; nothing names a file.
/// </summary>
public sealed record ReportMarkup
{
    /// <summary>Ready or NotLoaded.</summary>
    public string Status { get; init; } = "NotLoaded";

    public long BuildMs { get; init; }

    public long SurveyMs { get; init; }

    public int Views { get; init; }

    public int ViewsProjected { get; init; }

    public int Scripts { get; init; }

    public int ScriptsParsed { get; init; }

    public int Stylesheets { get; init; }

    /// <summary>Files that couldn't be read for navigation (an unexpected shape): a count only.</summary>
    public int Unreadable { get; init; }

    public IReadOnlyList<ReportLinkKind> Links { get; init; } = [];

    /// <summary>Identifiers in views' C# (as the views wrote them) by where they resolved.</summary>
    public ReportResolution RazorIdentifiers { get; init; } = new();
}

public sealed record ReportLinkKind
{
    /// <summary>Partial, ViewComponent, TagHelper, PageLink, Handler, Ajax, Script, Bundle, Layout, IdSelector, Class…</summary>
    public string Kind { get; init; } = "";

    public int Resolved { get; init; }

    public int Ambiguous { get; init; }

    public int Unresolved { get; init; }
}

/// <summary>Identifiers by where they resolved, as counts and percentages (one decimal).</summary>
public sealed record ReportResolution
{
    public int Identifiers { get; init; }

    public double SourcePercent { get; init; }

    public double MetadataPercent { get; init; }

    public double UnresolvedPercent { get; init; }
}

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

public sealed record ReportSkippedProject
{
    public string Project { get; init; } = "";

    /// <summary>InvalidXml, Unreadable or Other.</summary>
    public string Reason { get; init; } = "";
}

public sealed record ReportOutcome
{
    public bool FellBack { get; init; }

    /// <summary>NoEntryPoint, OverBudget, Failed or Other; empty when slicing did not fall back.</summary>
    public string FallbackClass { get; init; } = "";

    /// <summary>The step slicing stopped in (Index, Links, Slicing), when it stopped.</summary>
    public string StoppedIn { get; init; } = "";
}

public sealed record ReportTimings
{
    public long IndexMs { get; init; }

    public long LinksMs { get; init; }

    public long SlicingMs { get; init; }

    public long TotalMs { get; init; }

    /// <summary>The slices came from the engine's cache, so links and slicing took no time.</summary>
    public bool FromCache { get; init; }

    public int RepositoryFiles { get; init; }

    public int IndexedFiles { get; init; }

    public int ChangedFiles { get; init; }
}

/// <summary>Files, changed lines and lines left to read (open) for one group.</summary>
public sealed record ReportCount
{
    public int Files { get; init; }

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }
}

public sealed record ReportChange
{
    public int Files { get; init; }

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }

    public int FoldedLines { get; init; }

    public int TestFiles { get; init; }

    public IReadOnlyDictionary<string, int> ByChangeKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ReportCount> ByExtension { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ReportCount> ByRole { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    /// <summary>Changed files the indexer does not read for links, by extension.</summary>
    public IReadOnlyDictionary<string, int> NotIndexedByExtension { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>Changed files by folder depth (segments above the file).</summary>
    public IReadOnlyDictionary<string, int> ByFolderDepth { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}

public sealed record ReportRepository
{
    public int Files { get; init; }

    public int CSharpFiles { get; init; }

    public int RazorFiles { get; init; }

    public int ScriptFiles { get; init; }

    public int WebFormsFiles { get; init; }

    public IReadOnlyDictionary<string, int> ByExtension { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, int> NotIndexedByExtension { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}

/// <summary>The repository's conventions as counts: they decide which link rules matter.</summary>
public sealed record ReportConventions
{
    public int Pages { get; init; }

    /// <summary>Pages whose <c>@page</c> directive has a route template.</summary>
    public int PagesWithRouteTemplate { get; init; }

    public int PageModels { get; init; }

    public int Areas { get; init; }

    public int Partials { get; init; }

    public int Layouts { get; init; }

    public int ViewImports { get; init; }

    public int ViewStarts { get; init; }

    public int ViewComponentClasses { get; init; }

    public int ViewComponentViews { get; init; }

    public int TagHelperClasses { get; init; }

    public int OtherViews { get; init; }

    public int Controllers { get; init; }

    public int MinimalApiRoutes { get; init; }

    public int HostedServices { get; init; }

    public int DbContexts { get; init; }

    public int Interfaces { get; init; }

    public int TestFiles { get; init; }

    public int WebFormsPages { get; init; }

    public int WebFormsControls { get; init; }

    public int WebFormsMasters { get; init; }

    public ReportScriptLoading Scripts { get; init; } = new();

    public ReportInjection Injection { get; init; } = new();

    /// <summary>Element ids by how many views declare each one ("1", "2", "3", "4-10", "11-100", "101+").</summary>
    public IReadOnlyDictionary<string, int> IdsByDeclaringViews { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}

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

public sealed record ReportInjection
{
    public int Class { get; init; }

    public int Interface { get; init; }

    /// <summary><c>IEnumerable&lt;T&gt;</c>, <c>Lazy&lt;T&gt;</c>, <c>IOptions&lt;T&gt;</c> and the like.</summary>
    public int Wrapped { get; init; }

    /// <summary>Types the repository does not declare (framework or packages).</summary>
    public int External { get; init; }

    public int FromServices { get; init; }

    public int RazorInject { get; init; }

    /// <summary>Interfaces declared in the repository, by how many implementations they have ("0", "1", "2", "3", "4+").</summary>
    public IReadOnlyDictionary<string, int> InterfacesByImplementations { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}

public sealed record ReportLinks
{
    public int Total { get; init; }

    public IReadOnlyDictionary<string, int> ByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>Possible links by the class of their reason (never the reason itself).</summary>
    public IReadOnlyDictionary<string, int> PossibleByReason { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>File-to-file links between two changed files, by kind.</summary>
    public IReadOnlyDictionary<string, int> AmongChangedByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}

public sealed record ReportDiagnostics
{
    /// <summary>Open lines by where they landed (each file counted once per group).</summary>
    public IReadOnlyDictionary<string, ReportCount> ByGroup { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    /// <summary>Open lines in Shared and Unlinked as a share of all open lines (0 to 1).</summary>
    public double OutsideFeatureShare { get; init; }

    public IReadOnlyDictionary<string, ReportCount> LeftoverByExtension { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, ReportCount> LeftoverByRole { get; init; } = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);

    public int FeatureSlices { get; init; }

    public int OneFileSlices { get; init; }

    public int OversizeThreshold { get; init; }

    public int OversizeSlices { get; init; }

    public int LargestSliceFiles { get; init; }

    public int TestSeededSlices { get; init; }

    public int RepeatedFiles { get; init; }

    public int ExtraPlacements { get; init; }

    public int RepeatedOpenLines { get; init; }

    public ReportLeftoverLinks LeftoverLinks { get; init; } = new();

    /// <summary>Files in "nothing uses it" that a changed file links to, and those links by kind.</summary>
    public int UnusedButLinkedFromChanged { get; init; }

    public IReadOnlyDictionary<string, int> UnusedButLinkedByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    /// <summary>Files in each handler section kind ("Page", "OnGet", "OnPost"…).</summary>
    public IReadOnlyDictionary<string, int> SectionFiles { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);
}

/// <summary>Links that touch Shared and Unlinked files: among themselves, and to files inside a feature slice.</summary>
public sealed record ReportLeftoverLinks
{
    public int LeftoverFiles { get; init; }

    public IReadOnlyDictionary<string, int> AmongLeftoversByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public IReadOnlyDictionary<string, int> ToFeatureByKind { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public int FilesLinkedToFeature { get; init; }

    public int FilesLinkedOnlyToLeftovers { get; init; }

    public int OpenLinesInLinkedFiles { get; init; }

    /// <summary>Connected groups of leftover files (links of any kind among them), largest first.</summary>
    public IReadOnlyList<IReadOnlyList<string>> Groups { get; init; } = [];
}

public sealed record ReportSlice
{
    /// <summary>The slice's pseudonym ("S3").</summary>
    public string Slice { get; init; } = "";

    public string Kind { get; init; } = "";

    public string Seed { get; init; } = "";

    public int FileCount { get; init; }

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }

    public IReadOnlyList<ReportSection> Sections { get; init; } = [];

    public int PossibleLinks { get; init; }

    public IReadOnlyDictionary<string, int> PossibleByReason { get; init; } = new SortedDictionary<string, int>(StringComparer.Ordinal);

    public int PageLinks { get; init; }

    /// <summary>
    /// What the slice is beyond its kind: which supporting group (SiteWide, Styles, OtherTests, BuildAndConfig,
    /// Infrastructure, Docs, OtherFiles), or PagesTogether for pages read together by folder. Empty otherwise.
    /// </summary>
    public string Group { get; init; } = "";

    /// <summary>
    /// The line under the slice's title, as a class: UsedBySlices, UsedByShared, ReachedFromUnchanged, UsedByUnchanged,
    /// NothingUses, or None.
    /// </summary>
    public string Caption { get; init; } = "";

    /// <summary>The shared groups this slice uses (their stand-ins): its files there are read once, in that group.</summary>
    public IReadOnlyList<string> Uses { get; init; } = [];

    /// <summary>For a shared group: how many slices use it.</summary>
    public int UsedBy { get; init; }

    public IReadOnlyList<ReportSliceFile> Files { get; init; } = [];

    /// <summary>Slice fields this report version does not know, made safe (numbers, kinds, pseudonyms).</summary>
    public IReadOnlyDictionary<string, object> Extra { get; init; } = new SortedDictionary<string, object>(StringComparer.Ordinal);
}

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

public sealed record ReportSliceFile
{
    /// <summary>The file's pseudonym ("F12").</summary>
    public string File { get; init; } = "";

    /// <summary>An allowlisted framework file name (_Layout, Program…), else empty.</summary>
    public string Name { get; init; } = "";

    /// <summary>The folder: allowlisted segments kept, every other segment a pseudonym ("src/d2/Pages/d7").</summary>
    public string Folder { get; init; } = "";

    public string Extension { get; init; } = "";

    public string Role { get; init; } = "";

    public bool Test { get; init; }

    public string Change { get; init; } = "";

    public int ChangedLines { get; init; }

    public int OpenLines { get; init; }

    public int FoldedLines { get; init; }

    /// <summary>Why the file is here, as a kind: an EdgeKind, or Seed, TestSeed, Reached, UsedBySlices, Unreached, Deleted, Mechanical, Other.</summary>
    public string Via { get; init; } = "";

    /// <summary>The section pseudonym ("Page", "H2"); empty when the slice is not split.</summary>
    public string Section { get; init; } = "";

    public int ChangedMembers { get; init; }

    public int OutsideCallers { get; init; }

    /// <summary>Other slices holding the same file.</summary>
    public IReadOnlyList<string> AlsoIn { get; init; } = [];

    public IReadOnlyDictionary<string, object> Extra { get; init; } = new SortedDictionary<string, object>(StringComparer.Ordinal);
}

public sealed record ReportEdge
{
    public string From { get; init; } = "";

    public string To { get; init; } = "";

    public string Kind { get; init; } = "";

    /// <summary>The kind makes slice membership (not PageLink, Possible or SiteWide).</summary>
    public bool Membership { get; init; }

    /// <summary>The slicer used this link to place the target file.</summary>
    public bool Placed { get; init; }

    /// <summary>How many links of this kind join the two files (members and lines folded together).</summary>
    public int Count { get; init; }
}
