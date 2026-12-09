using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Lumen.Domain;

namespace Lumen.Roslyn.Slicing.Report;

/// <summary>How long each slicing step took, and where it stopped if it did (Index, Links or Slicing).</summary>
public sealed record SliceRunTimes
{
    public TimeSpan Index { get; init; }

    public TimeSpan Links { get; init; }

    public TimeSpan Slicing { get; init; }

    public TimeSpan Total { get; init; }

    public bool FromCache { get; init; }

    public string StoppedIn { get; init; } = "";
}

/// <summary>Everything a report is built from: the head's link graph, the change, and the slicer's result.</summary>
public sealed record SlicingReportInput(LinkGraph Graph, IReadOnlyList<ChangedFileFacts> Facts, SliceResult Result)
{
    public SlicerOptions Options { get; init; } = new();

    /// <summary>PullRequest or LocalBranch.</summary>
    public string Target { get; init; } = "LocalBranch";

    public SliceRunTimes Times { get; init; } = new();

    /// <summary>The views' text at head, for counting <c>@section Scripts</c>; optional (only counts are kept).</summary>
    public IReadOnlyDictionary<string, string>? ViewTexts { get; init; }

    /// <summary>A feature slice with more files than this is counted as oversize.</summary>
    public int OversizeFiles { get; init; } = 15;

    /// <summary>Symbol resolution figures for the head's code workspace; null when there are none.</summary>
    public Symbols.ResolutionSurvey? Symbols { get; init; }

    /// <summary>Ready, NotAvailable or NotLoaded (see <see cref="ReportSymbols.Status"/>).</summary>
    public string SymbolsStatus { get; init; } = "NotLoaded";
}

/// <summary>A built report and the stand-ins it handed out (which the leak check knows are not names).</summary>
public sealed record BuiltReport(SlicingReport Report, IReadOnlySet<string> StandIns);

/// <summary>
/// Builds a <see cref="SlicingReport"/> from the slicer's own data. Names never pass through: files, folders, slices and
/// handler sections become stand-ins, reasons become their edge kind or a fixed class, and slice or file fields this
/// version doesn't know are reduced to numbers, kinds and stand-ins.
/// </summary>
public static partial class SlicingReportBuilder
{
    // The words the report itself is written in. The leak check allows these and nothing else besides stand-ins,
    // numbers and the allowlist.
    private static readonly string[] Words =
    [
        "Seed", "TestSeed", "Reached", "UsedBySlices", "Unreached", "Deleted", "Mechanical", "Other", "None",
        "UsedBySliceAndShared", "UsedByShared", "ReachedFromUnchanged", "UsedByUnchanged", "NothingUses", "Startup", "Supporting",
        "SiteWide", "Styles", "OtherTests", "BuildAndConfig", "Infrastructure", "Docs", "OtherFiles", "PagesTogether", "Controller", "Action",
        "NoEntryPoint", "OverBudget", "Failed", "Index", "Links", "Slicing", "PullRequest", "LocalBranch",
        "SeveralImplementations", "InjectedCollection", "PageLinkBuiltAtRunTime", "UrlBuiltAtRunTime", "IdInManyViews",
        "IdInFewViews", "UnresolvedHandlerUrl", "Page", "other", "none", "kelpie", "slicing", "report", "slicer",
        "Ready", "NotAvailable", "NotLoaded", "Plain", "Web", "Razor", "Worker", "BlazorWebAssembly", "Legacy", "Fallback",
        "NetCore", "NetStandard", "NetFramework", "Unknown", "InvalidXml", "Unreadable", "FrameworkStandIn", "PackMissing", "NoProject",
        "Partial", "ViewComponent", "TagHelper", "PageLink", "Handler", "Ajax", "Script", "Bundle", "Layout", "IdSelector", "ClassSelector",
        "Class", "ClassUse", "Import", "StyleImport", "StyleName", "Global", "CodeBehind", "Inherits", "MasterPage", "Control", "Model", "Inject",
    ];

    /// <summary>The fixed lines of the summary; numbers and report words are filled in.</summary>
    internal static readonly string[] SummaryTemplates =
    [
        "Anonymized slicing report. Every name is a stand-in: F file, S slice, d folder, H handler section, P project, V other value; numbers are random per report.",
        "Change: {0} files, {1} changed lines, {2} open lines to read, {3} folded.",
        "Outcome: {0} slices, {1} of them feature slices.",
        "Outcome: fell back to the file list ({0}).",
        "Open lines outside feature slices: {0} percent (Shared {1}, Group {6}, UnlinkedUsed {2}, UnlinkedUnused {3}, Supporting {7}); Deleted {4}; MechanicalOnly {5}.",
        "Feature slices: {0}; one file {1}; over {2} files {3}; seeded by a test {4}; largest {5} files.",
        "Files in more than one slice: {0}, repeating {1} open lines.",
        "Leftover files (outside feature slices): {0}; linked to a feature slice {1}; linked only to other leftovers {2}; connected groups {3}.",
        "Files in UnlinkedUnused that a changed file links to: {0}.",
        "Changed files the index does not read: {0}.",
        "Timings: index {0} ms, links {1} ms, slicing {2} ms, total {3} ms{4}.",
        " (slices from cache)",
        "Repository: {0} files; {1} pages, {2} partials, {3} view components, {4} tag helpers, {5} layouts, {6} areas, {7} scripts.",
        "Symbols: {0} projects, {1} files; identifiers to source {2} percent, to metadata {3} percent, unresolved {4} percent ({5} percent of repository names unresolved); packages found {6}, missing {7}.",
        "Symbols: {0}.",
        "Markup: {0} views ({1} with C#), {2} scripts, {3} stylesheets; links resolved {4}, ambiguous {5}, unresolved {6}; Razor identifiers to source {7} percent, to metadata {8} percent, unresolved {9} percent.",
    ];

    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal)
    {
        "IEnumerable", "IList", "ICollection", "IReadOnlyList", "IReadOnlyCollection", "List", "Func", "Lazy", "IOptions", "IOptionsSnapshot", "IOptionsMonitor",
    };

    private static readonly HashSet<string> KnownSliceProperties = new(StringComparer.Ordinal)
    {
        nameof(Domain.Slice.Id), nameof(Domain.Slice.Title), nameof(Domain.Slice.Kind), nameof(Domain.Slice.SeedPath), nameof(Domain.Slice.Files),
        nameof(Domain.Slice.Seed), nameof(Domain.Slice.Sections), nameof(Domain.Slice.PossibleLinks), nameof(Domain.Slice.PageLinks), nameof(Domain.Slice.Caption),
        nameof(Domain.Slice.Uses), "EqualityContract",
    };

    private static readonly HashSet<string> KnownFileProperties = new(StringComparer.Ordinal)
    {
        nameof(SliceFile.Path), nameof(SliceFile.Order), nameof(SliceFile.Why), nameof(SliceFile.Members), nameof(SliceFile.Section),
        nameof(SliceFile.OutsideCallers), "EqualityContract",
    };

    /// <summary>Every word the report may contain besides stand-ins, numbers and the allowlist.</summary>
    public static IReadOnlySet<string> Vocabulary { get; } = BuildVocabulary();

    public static BuiltReport Build(SlicingReportInput input, Random random)
    {
        LinkGraph graph = input.Graph;
        RepositoryIndex index = graph.Index;
        SliceResult result = input.Result;
        Dictionary<string, ChangedFileFacts> facts = input.Facts.GroupBy(f => f.Path, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
        Pseudonyms names = new Pseudonyms(facts.Keys, random);
        int Open(string path) => facts.TryGetValue(path, out ChangedFileFacts? f) ? f.OpenLines : 0;

        // Slices in a structural order (kind, size), ties broken by the random file stand-ins.
        List<(Slice Slice, List<string> Files)> ordered = result.Slices
            .Select(s => (Slice: s, Files: s.Files.Select(f => f.Path).Where(names.IsFile).ToList()))
            .OrderBy(s => (int)s.Slice.Kind)
            .ThenByDescending(s => s.Files.Count)
            .ThenByDescending(s => s.Files.Sum(Open))
            .ThenBy(s => s.Files.Count == 0 ? int.MaxValue : s.Files.Min(p => Number(names.File(p))))
            .ToList();
        Dictionary<Slice, string> sliceNames = new Dictionary<Domain.Slice, string>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < ordered.Count; i++)
        {
            sliceNames[ordered[i].Slice] = names.Add($"S{i + 1}");
        }

        ILookup<string, string> slicesByPath = ordered.SelectMany(s => s.Files.Distinct(StringComparer.Ordinal).Select(p => (Path: p, Name: sliceNames[s.Slice])))
            .ToLookup(x => x.Path, x => x.Name, StringComparer.Ordinal);
        Dictionary<string, EdgeKind> reasonKinds = new Dictionary<string, EdgeKind>(StringComparer.Ordinal);
        foreach (Link link in graph.All)
        {
            reasonKinds.TryAdd(link.Reason, link.Kind);
        }

        Dictionary<string, string> sliceIds = result.Slices.ToDictionary(s => s.Id, s => sliceNames[s], StringComparer.Ordinal);
        List<ReportSlice> slices = ordered.Select(o => SliceOf(o.Slice, sliceNames[o.Slice], index, facts, names, slicesByPath, reasonKinds, sliceIds)).ToList();
        slices = [.. slices.Select(s => s with { UsedBy = slices.Count(other => other.Uses.Contains(s.Slice)) })];

        SlicingReport report = new SlicingReport
        {
            Slicer = Slicer.Version,
            Target = input.Target is "PullRequest" ? "PullRequest" : "LocalBranch",
            Outcome = new ReportOutcome
            {
                FellBack = result.FellBack,
                FallbackClass = result.FellBack ? FallbackClass(result.FallbackReason) : "",
                StoppedIn = input.Times.StoppedIn is "Index" or "Links" or "Slicing" ? input.Times.StoppedIn : "",
            },
            Timings = new ReportTimings
            {
                IndexMs = (long)input.Times.Index.TotalMilliseconds,
                LinksMs = (long)input.Times.Links.TotalMilliseconds,
                SlicingMs = (long)input.Times.Slicing.TotalMilliseconds,
                TotalMs = (long)(input.Times.Total > TimeSpan.Zero ? input.Times.Total : result.Duration).TotalMilliseconds,
                FromCache = input.Times.FromCache,
                RepositoryFiles = index.AllPaths.Count,
                IndexedFiles = index.CSharp.Count + index.Razor.Count + index.Scripts.Count + index.WebForms.Count + index.Styles.Count + index.BuildConfigs.Count,
                ChangedFiles = facts.Count,
            },
            Change = ChangeOf(index, facts.Values),
            Repository = RepositoryOf(index),
            Conventions = ConventionsOf(graph, input.ViewTexts),
            Links = LinksOf(graph, facts),
            Diagnostics = DiagnosticsOf(graph, result, ordered.Select(o => o.Slice).ToList(), slices, facts, names, input.OversizeFiles),
            Slices = slices,
            Edges = EdgesOf(graph, result, facts, names),
            Symbols = SymbolsOf(input, names, random),
        };

        return new BuiltReport(report with { Summary = SummaryOf(report) }, names.Assigned);
    }

    // ---------------------------------------------------------------- slices

    private static ReportSlice SliceOf(
        Domain.Slice slice,
        string name,
        RepositoryIndex index,
        Dictionary<string, ChangedFileFacts> facts,
        Pseudonyms names,
        ILookup<string, string> slicesByPath,
        Dictionary<string, EdgeKind> reasonKinds,
        Dictionary<string, string> sliceIds)
    {
        // Sections in the slice's own order; the page's files keep "Page", each handler gets a stand-in.
        Dictionary<string, (string Name, string Kind, bool Named)> sectionNames = new Dictionary<string, (string Name, string Kind, bool Named)>(StringComparer.Ordinal);
        foreach (string section in slice.Sections.Concat(slice.Files.Select(f => f.Section)).Where(s => s.Length > 0))
        {
            if (!sectionNames.ContainsKey(section))
            {
                (string kind, bool named) = SectionKind(section);
                sectionNames[section] = (kind is "Page" or "Controller" ? kind : names.Add($"H{sectionNames.Count(s => s.Value.Name is not ("Page" or "Controller")) + 1}"), kind, named);
            }
        }

        List<ReportSliceFile> files = slice.Files.Where(f => names.IsFile(f.Path)).Select(f =>
        {
            ChangedFileFacts fact = facts[f.Path];
            return new ReportSliceFile
            {
                File = names.File(f.Path),
                Name = ReportAllowlist.FileName(Stem(f.Path)) ?? "",
                Folder = names.Folder(f.Path),
                Extension = ReportAllowlist.ExtensionOf(f.Path),
                Role = Slicer.Role(index, f.Path).ToString(),
                Test = TestPaths.IsTest(f.Path),
                Change = fact.Kind.ToString(),
                ChangedLines = fact.ChangedLines,
                OpenLines = fact.OpenLines,
                FoldedLines = Math.Max(0, fact.ChangedLines - fact.OpenLines),
                Via = Via(slice, f, reasonKinds),
                Section = f.Section.Length > 0 && sectionNames.TryGetValue(f.Section, out (string Name, string Kind, bool Named) s) ? s.Name : "",
                ChangedMembers = f.Members.Count,
                OutsideCallers = f.OutsideCallers,
                AlsoIn = [.. slicesByPath[f.Path].Where(n => n != name).Distinct(StringComparer.Ordinal).OrderBy(Number)],
                Extra = Extra(f, KnownFileProperties, names, sliceIds),
            };
        }).OrderBy(f => f.Role == nameof(NodeRole.Test) ? 1 : 0).ThenBy(f => Number(f.File)).ToList();

        return new ReportSlice
        {
            Slice = name,
            Kind = slice.Kind.ToString(),
            Seed = slice.Seed?.ToString() ?? "",
            FileCount = files.Count,
            ChangedLines = files.Sum(f => f.ChangedLines),
            OpenLines = files.Sum(f => f.OpenLines),
            Sections = [.. sectionNames.Values.Select(s => new ReportSection { Section = s.Name, Kind = s.Kind, Named = s.Named, Files = files.Count(f => f.Section == s.Name) })],
            PossibleLinks = slice.PossibleLinks.Count,
            PossibleByReason = Counts(slice.PossibleLinks.Select(l => PossibleClass(l.Reason))),
            PageLinks = slice.PageLinks.Count,
            Group = GroupOf(slice),
            Caption = WhyClass(slice.Caption),
            Uses = [.. slice.Uses.Select(id => sliceIds.GetValueOrDefault(id)).OfType<string>().OrderBy(Number)],
            Files = files,
            Extra = Extra(slice, KnownSliceProperties, names, sliceIds),
        };
    }

    /// <summary>Why a file is in its slice, as a kind; the slicer's words (which name things) are never copied.</summary>
    private static string Via(Domain.Slice slice, SliceFile file, Dictionary<string, EdgeKind> reasonKinds)
    {
        string seed = slice.SeedPath;
        if (slice.Kind == SliceKind.Feature && seed.Length > 0 && (file.Path == seed || file.Path == seed + ".cs" || seed.StartsWith(file.Path + "#", StringComparison.Ordinal)))
        {
            return slice.Seed == SeedKind.TestOnly ? "TestSeed" : "Seed";
        }

        // The slicer wraps a link's reason in a few fixed phrases: the link's kind is what is reported.
        string why = file.Why;
        foreach (string suffix in new[] { " (shared code)", "; nothing else uses it", ", which did not change", ": site-wide" })
        {
            if (why.EndsWith(suffix, StringComparison.Ordinal))
            {
                why = why[..^suffix.Length];
            }
        }

        if (reasonKinds.TryGetValue(why, out EdgeKind kind))
        {
            return kind.ToString();
        }

        return slice.Kind switch
        {
            SliceKind.Deleted => "Deleted",
            SliceKind.MechanicalOnly => "Mechanical",
            _ when why is "reached from the entry point" or "used by the code above" => "Reached",

            // Pages read together by folder: each is still the entry point it was.
            SliceKind.Feature when SeedPhrases.Any(p => why.StartsWith(p, StringComparison.Ordinal)) => "Seed",
            _ when WhyClass(why) is var known and not "None" => known,
            SliceKind.Supporting => "Supporting",
            SliceKind.UnlinkedUsed or SliceKind.UnlinkedUnused => "Unreached",
            _ => "Other",
        };
    }

    private static readonly string[] SeedPhrases = ["page `", "WebForms page `", "controller `", "hosted service `", "middleware `", "filter `", "minimal API "];

    /// <summary>The slicer's fixed phrases for how a file or slice is used, as a class. Never the phrase itself: it names slices and pages.</summary>
    private static string WhyClass(string why) => why switch
    {
        "" => "None",
        "used by shared code" => "UsedByShared",
        "nothing uses it" or "nothing outside this change uses it" or "no view or stylesheet in the repository loads it" => "NothingUses",
        "no changed page, handler or test reaches it" => "Unreached",
        _ when why.StartsWith("reached from ", StringComparison.Ordinal) => "ReachedFromUnchanged",
        _ when why.StartsWith("used by ", StringComparison.Ordinal) && (why.EndsWith(" unchanged file", StringComparison.Ordinal) || why.EndsWith(" unchanged files", StringComparison.Ordinal)) => "UsedByUnchanged",
        _ when why.StartsWith("used by ", StringComparison.Ordinal) && why.EndsWith(" and by shared code", StringComparison.Ordinal) => "UsedBySliceAndShared",
        _ when why.StartsWith("used by ", StringComparison.Ordinal) => "UsedBySlices",
        _ when why.StartsWith("app startup", StringComparison.Ordinal) => "Startup",
        _ when why.StartsWith("site-wide", StringComparison.Ordinal) || why.StartsWith("the layout of ", StringComparison.Ordinal) || why.StartsWith("applies to ", StringComparison.Ordinal) => "SiteWide",
        _ => "None",
    };

    /// <summary>Which supporting group a slice is (by the slicer's own id for it), or pages read together by folder.</summary>
    private static string GroupOf(Domain.Slice slice)
    {
        if (slice.Kind == SliceKind.Feature)
        {
            return slice.Seed is SeedKind.RazorPage or SeedKind.WebFormsPage && slice.Id == Domain.Slice.IdFor(SliceKind.Feature, "area:" + slice.SeedPath) ? "PagesTogether" : "";
        }

        if (slice.Kind != SliceKind.Supporting)
        {
            return "";
        }

        foreach ((string key, string name) in new[] { ("site", "SiteWide"), ("styles", "Styles"), ("tests", "OtherTests"), ("config", "BuildAndConfig"), ("infra", "Infrastructure"), ("docs", "Docs"), ("other", "OtherFiles") })
        {
            if (slice.Id == Domain.Slice.IdFor(SliceKind.Supporting, key))
            {
                return name;
            }
        }

        return "Other";
    }

    /// <summary>"OnPostSave" → (OnPost, named); "OnGet" → (OnGet, not named); "Page" → Page.</summary>
    private static (string Kind, bool Named) SectionKind(string section)
    {
        if (section is "Page" or "Controller")
        {
            return (section, false);
        }

        if (!LinkResolver.IsHandler(section))
        {
            // In a controller slice, a sub-section is one of its actions.
            return ("Action", true);
        }

        (string verb, string name) = LinkResolver.HandlerParts(section);
        return ("On" + verb, name.Length > 0);
    }

    /// <summary>
    /// Slice and file fields this version doesn't know (added by a later slicer): numbers, flags and kinds as they are;
    /// text becomes a file, slice or value stand-in. Nothing else is kept.
    /// </summary>
    private static SortedDictionary<string, object> Extra(object item, HashSet<string> known, Pseudonyms names, Dictionary<string, string> sliceIds) =>
        ExtraFields(item, known, text => names.IsFile(text) ? names.File(text) : sliceIds.TryGetValue(text, out string? slice) ? slice : names.Value(text));

    /// <summary>
    /// The public fields of <paramref name="item"/> not in <paramref name="known"/>, made safe: numbers, flags and enum
    /// names kept, each text replaced by <paramref name="standIn"/>, other collections by their count.
    /// </summary>
    public static SortedDictionary<string, object> ExtraFields(object item, IReadOnlySet<string> known, Func<string, string> standIn)
    {
        SortedDictionary<string, object> extra = new SortedDictionary<string, object>(StringComparer.Ordinal);
        foreach (PropertyInfo property in item.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => !known.Contains(p.Name) && p.GetIndexParameters().Length == 0))
        {
            string key = Camel(property.Name);
            object? value;
            try
            {
                value = property.GetValue(item);
            }
            catch (TargetInvocationException)
            {
                continue;
            }

            switch (value)
            {
                case null:
                    break;
                case bool or int or long or double:
                    extra[key] = value;
                    break;
                case Enum e:
                    extra[key] = Enum.IsDefined(e.GetType(), e) ? e.ToString() : Convert.ToInt64(e, CultureInfo.InvariantCulture);
                    break;
                case string text:
                    extra[key] = text.Length == 0 ? "" : standIn(text);
                    break;
                case IEnumerable<string> texts:
                    extra[key] = texts.Select(t => t.Length == 0 ? "" : standIn(t)).ToList();
                    break;
                case System.Collections.ICollection collection:
                    extra[key] = collection.Count;
                    break;
            }
        }

        return extra;
    }

    // ---------------------------------------------------------------- change and repository

    private static ReportChange ChangeOf(RepositoryIndex index, IEnumerable<ChangedFileFacts> changes)
    {
        List<ChangedFileFacts> list = changes.ToList();
        return new ReportChange
        {
            Files = list.Count,
            ChangedLines = list.Sum(f => f.ChangedLines),
            OpenLines = list.Sum(f => f.OpenLines),
            FoldedLines = list.Sum(f => Math.Max(0, f.ChangedLines - f.OpenLines)),
            TestFiles = list.Count(f => TestPaths.IsTest(f.Path)),
            ByChangeKind = Counts(list.Select(f => f.Kind.ToString())),
            ByExtension = Totals(list, f => ReportAllowlist.ExtensionOf(f.Path)),
            ByRole = Totals(list, f => Slicer.Role(index, f.Path).ToString()),
            NotIndexedByExtension = Counts(list.Where(f => !RepositoryIndex.IsIndexed(f.Path)).Select(f => ReportAllowlist.ExtensionOf(f.Path))),
            ByFolderDepth = Counts(list.Select(f => (f.Path.Count(c => c == '/')).ToString(CultureInfo.InvariantCulture))),
        };
    }

    private static ReportRepository RepositoryOf(RepositoryIndex index) => new()
    {
        Files = index.AllPaths.Count,
        CSharpFiles = index.CSharp.Count,
        RazorFiles = index.Razor.Count,
        ScriptFiles = index.Scripts.Count,
        WebFormsFiles = index.WebForms.Count,
        ByExtension = Counts(index.AllPaths.Select(ReportAllowlist.ExtensionOf)),
        NotIndexedByExtension = Counts(index.AllPaths.Where(p => !RepositoryIndex.IsIndexed(p)).Select(ReportAllowlist.ExtensionOf)),
    };

    private static ReportConventions ConventionsOf(LinkGraph graph, IReadOnlyDictionary<string, string>? viewTexts)
    {
        RepositoryIndex index = graph.Index;
        List<RazorFile> views = index.Razor.Values.ToList();
        List<TypeInfo> types = index.Types.ToList();
        static bool IsViewImports(RazorFile v) => Path.GetFileName(v.Path).Equals("_ViewImports.cshtml", StringComparison.OrdinalIgnoreCase);
        static bool IsViewStart(RazorFile v) => Path.GetFileName(v.Path).Equals("_ViewStart.cshtml", StringComparison.OrdinalIgnoreCase);
        static bool IsComponentView(RazorFile v) => v.Path.Contains("/Components/", StringComparison.OrdinalIgnoreCase);
        List<TypeInfo> interfaces = types.Where(t => t.IsInterface).ToList();

        return new ReportConventions
        {
            Pages = views.Count(v => v.PageRoute is not null),
            PagesWithRouteTemplate = views.Count(v => !string.IsNullOrWhiteSpace(v.PageRoute)),
            PageModels = index.CSharp.Keys.Count(p => p.EndsWith(".cshtml.cs", StringComparison.OrdinalIgnoreCase)),
            Areas = index.AllPaths.Select(AreaOf).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            Partials = views.Count(v => v.PageRoute is null && v.IsPartial),
            Layouts = views.Count(v => v.IsLayout),
            ViewImports = views.Count(IsViewImports),
            ViewStarts = views.Count(IsViewStart),
            ViewComponentClasses = types.Count(t => !t.IsInterface && (t.DerivesFrom("ViewComponent") || t.SimpleName.EndsWith("ViewComponent", StringComparison.Ordinal))),
            ViewComponentViews = views.Count(IsComponentView),
            TagHelperClasses = types.Count(t => t.DerivesFrom("TagHelper") || t.DerivesFrom("ITagHelper")),
            OtherViews = views.Count(v => v.PageRoute is null && !v.IsPartial && !v.IsLayout && !IsViewImports(v) && !IsViewStart(v) && !IsComponentView(v)),
            Controllers = types.Count(t => t.DerivesFrom("Controller") || t.DerivesFrom("ControllerBase") || t.Attributes.Contains("ApiController")),
            MinimalApiRoutes = index.CSharp.Values.Sum(f => f.MinimalApis.Count),
            HostedServices = types.Count(t => t.DerivesFrom("BackgroundService") || t.DerivesFrom("IHostedService")),
            DbContexts = types.Count(LinkResolver.IsDbContext),
            Interfaces = interfaces.Count,
            TestFiles = index.AllPaths.Count(p => TestPaths.IsTest(p) && p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)),
            WebFormsPages = index.WebForms.Keys.Count(p => p.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase)),
            WebFormsControls = index.WebForms.Keys.Count(p => p.EndsWith(".ascx", StringComparison.OrdinalIgnoreCase)),
            WebFormsMasters = index.WebForms.Keys.Count(p => p.EndsWith(".master", StringComparison.OrdinalIgnoreCase)),
            Scripts = ScriptsOf(graph, viewTexts),
            Injection = InjectionOf(index, types, interfaces),
            IdsByDeclaringViews = Counts(views.SelectMany(v => v.Ids.Select(i => (Id: i.Value, v.Path))).GroupBy(x => x.Id, StringComparer.Ordinal)
                .Select(g => Bucket(g.Select(x => x.Path).Distinct(StringComparer.Ordinal).Count(), [1, 2, 3, 4, 11, 101]))),
        };
    }

    private static ReportScriptLoading ScriptsOf(LinkGraph graph, IReadOnlyDictionary<string, string>? viewTexts)
    {
        RepositoryIndex index = graph.Index;
        List<Link> loads = graph.All.Where(l => l.Kind is EdgeKind.Script or EdgeKind.SiteWide && l.To.Length > 0).ToList();
        List<Link> scriptLoads = loads.Where(l => !l.To.EndsWith(".css", StringComparison.OrdinalIgnoreCase)).ToList();
        int From(Func<string, bool> where) => scriptLoads.Count(l => where(LinkGraph.FileOf(l.From)));
        bool View(string path, Func<RazorFile, bool> where) => index.Razor.TryGetValue(path, out RazorFile? v) && where(v);
        HashSet<string> loaded = scriptLoads.Select(l => l.To).ToHashSet(StringComparer.Ordinal);
        int vendoredPaths = index.AllPaths.Count(p => p.EndsWith(".js", StringComparison.OrdinalIgnoreCase) && !RepositoryIndex.IsIndexed(p));

        int sectionViews = -1;
        int afterSection = -1;
        if (viewTexts is not null)
        {
            sectionViews = 0;
            afterSection = 0;
            foreach ((string path, string text) in viewTexts)
            {
                Match match = SectionScripts().Match(text);
                if (!match.Success)
                {
                    continue;
                }

                sectionViews++;
                int line = text[..match.Index].Count(c => c == '\n') + 1;
                if (index.Razor.TryGetValue(path, out RazorFile? view))
                {
                    afterSection += view.Scripts.Count(s => s.Line >= line && !s.Value.EndsWith(".css", StringComparison.OrdinalIgnoreCase));
                }
            }
        }

        return new ReportScriptLoading
        {
            Scripts = index.Scripts.Count + vendoredPaths,
            Vendored = index.Scripts.Values.Count(s => s.IsVendored) + vendoredPaths,
            LoadedByNothing = index.Scripts.Values.Count(s => !s.IsVendored && !loaded.Contains(s.Path)),
            TagInPage = From(p => View(p, v => v.PageRoute is not null && !v.IsLayout)),
            TagInPartial = From(p => View(p, v => v.PageRoute is null && v.IsPartial)),
            TagInLayout = From(p => View(p, v => v.IsLayout)),
            TagInOtherView = From(p => View(p, v => v.PageRoute is null && !v.IsPartial && !v.IsLayout)),
            SrcInclude = scriptLoads.Count(l => l.Reason.Contains("asp-src-include", StringComparison.Ordinal)),
            ViewsWithSectionScripts = sectionViews,
            AfterSectionScripts = afterSection,
            WrittenByCSharp = From(index.CSharp.ContainsKey),
            TagInWebForms = From(index.WebForms.ContainsKey),
            Stylesheets = loads.Count - scriptLoads.Count,
        };
    }

    private static ReportInjection InjectionOf(RepositoryIndex index, List<TypeInfo> types, List<TypeInfo> interfaces)
    {
        int classes = 0, contracts = 0, wrapped = 0, external = 0, fromServices = 0;
        void Count(TypeRef parameter)
        {
            if (Wrappers.Contains(parameter.Name) && parameter.Arguments.Count > 0)
            {
                wrapped++;
                return;
            }

            IReadOnlyList<TypeInfo> named = index.Named(parameter.Name);
            if (named.Count == 0)
            {
                external++;
            }
            else if (named.Any(t => t.IsInterface))
            {
                contracts++;
            }
            else
            {
                classes++;
            }
        }

        foreach (TypeInfo type in types)
        {
            foreach (TypeRef parameter in type.Injected)
            {
                Count(parameter);
            }

            foreach (TypeRef parameter in type.Members.SelectMany(m => m.FromServices))
            {
                fromServices++;
                Count(parameter);
            }
        }

        Dictionary<string, int> implementers = types.Where(t => !t.IsInterface).SelectMany(t => t.BaseTypes.Select(b => b.Name).Distinct(StringComparer.Ordinal))
            .GroupBy(n => n, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        return new ReportInjection
        {
            Class = classes,
            Interface = contracts,
            Wrapped = wrapped,
            External = external,
            FromServices = fromServices,
            RazorInject = index.Razor.Values.Sum(v => v.Injected.Count),
            InterfacesByImplementations = Counts(interfaces.Select(i => Bucket(implementers.GetValueOrDefault(i.SimpleName), [0, 1, 2, 3, 4]))),
        };
    }

    private static ReportLinks LinksOf(LinkGraph graph, Dictionary<string, ChangedFileFacts> facts)
    {
        List<Link> all = graph.All.ToList();
        return new ReportLinks
        {
            Total = all.Count,
            ByKind = Counts(all.Select(l => l.Kind.ToString())),
            PossibleByReason = Counts(all.Where(l => l.Kind == EdgeKind.Possible).Select(l => PossibleClass(l.Reason))),
            AmongChangedByKind = Counts(FileLinks(graph).Where(x => facts.ContainsKey(x.From) && facts.ContainsKey(x.To)).Select(x => x.Link.Kind.ToString())),
        };
    }

    /// <summary>Links between two different files, at file level (members folded into their file).</summary>
    private static IEnumerable<(string From, string To, Link Link)> FileLinks(LinkGraph graph) =>
        graph.All.Where(l => l.To.Length > 0).Select(l => (From: LinkGraph.FileOf(l.From), To: LinkGraph.FileOf(l.To), Link: l)).Where(x => x.From != x.To);

    private static List<ReportEdge> EdgesOf(LinkGraph graph, SliceResult result, Dictionary<string, ChangedFileFacts> facts, Pseudonyms names)
    {
        HashSet<(string From, string To, string Reason)> placed = result.Edges.Select(e => (e.From, e.To, e.Reason)).ToHashSet();
        return
        [
            .. FileLinks(graph)
                .Where(x => facts.ContainsKey(x.From) && facts.ContainsKey(x.To))
                .GroupBy(x => (x.From, x.To, x.Link.Kind))
                .Select(g => new ReportEdge
                {
                    From = names.File(g.Key.From),
                    To = names.File(g.Key.To),
                    Kind = g.Key.Kind.ToString(),
                    Membership = g.First().Link.MakesMembership,
                    Placed = g.Any(x => placed.Contains((x.Link.From, x.Link.To, x.Link.Reason))),
                    Count = g.Count(),
                })
                .OrderBy(e => Number(e.From)).ThenBy(e => Number(e.To)).ThenBy(e => e.Kind, StringComparer.Ordinal),
        ];
    }

    // ---------------------------------------------------------------- diagnostics

    private static ReportDiagnostics DiagnosticsOf(
        LinkGraph graph,
        SliceResult result,
        List<Domain.Slice> slices,
        List<ReportSlice> reported,
        Dictionary<string, ChangedFileFacts> facts,
        Pseudonyms names,
        int oversize)
    {
        int Open(string path) => facts.TryGetValue(path, out ChangedFileFacts? f) ? f.OpenLines : 0;
        HashSet<string> placedPaths = slices.SelectMany(s => s.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        SortedDictionary<string, ReportCount> groups = new SortedDictionary<string, ReportCount>(StringComparer.Ordinal);
        foreach (IGrouping<SliceKind, Slice> kind in slices.GroupBy(s => s.Kind))
        {
            groups[kind.Key.ToString()] = Total(kind.SelectMany(s => s.Files).Select(f => f.Path).Distinct(StringComparer.Ordinal).Where(facts.ContainsKey).Select(p => facts[p]));
        }

        List<ChangedFileFacts> unplaced = facts.Values.Where(f => !placedPaths.Contains(f.Path)).ToList();
        if (unplaced.Count > 0)
        {
            groups["None"] = Total(unplaced);
        }

        int totalOpen = facts.Values.Sum(f => f.OpenLines);
        SliceKind[] leftoverKinds = new[] { SliceKind.Shared, SliceKind.Group, SliceKind.UnlinkedUsed, SliceKind.UnlinkedUnused, SliceKind.Supporting };
        HashSet<string> leftover = slices.Where(s => leftoverKinds.Contains(s.Kind)).SelectMany(s => s.Files).Select(f => f.Path).Where(facts.ContainsKey).ToHashSet(StringComparer.Ordinal);
        List<Slice> features = slices.Where(s => s.Kind == SliceKind.Feature).ToList();
        HashSet<string> inFeature = features.SelectMany(s => s.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);
        HashSet<string> unused = slices.Where(s => s.Kind == SliceKind.UnlinkedUnused).SelectMany(s => s.Files).Select(f => f.Path).ToHashSet(StringComparer.Ordinal);

        // Placements: a file in more than one slice is read more than once.
        List<IGrouping<string, string>> placements = slices.SelectMany(s => s.Files.Select(f => f.Path).Distinct(StringComparer.Ordinal)).GroupBy(p => p, StringComparer.Ordinal).Where(g => g.Count() > 1).ToList();

        // Leftovers that link to each other, or to a file inside a feature slice.
        List<string> among = new List<string>();
        List<string> toFeature = new List<string>();
        HashSet<string> nearFeature = new HashSet<string>(StringComparer.Ordinal);
        HashSet<string> nearLeftover = new HashSet<string>(StringComparer.Ordinal);
        Dictionary<string, string> parent = leftover.ToDictionary(p => p, p => p, StringComparer.Ordinal);
        string Find(string x) => parent[x] == x ? x : parent[x] = Find(parent[x]);
        List<string> unusedKinds = new List<string>();
        HashSet<string> unusedLinked = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string from, string to, Link link) in FileLinks(graph))
        {
            if (leftover.Contains(from) && leftover.Contains(to))
            {
                among.Add(link.Kind.ToString());
                nearLeftover.Add(from);
                nearLeftover.Add(to);
                parent[Find(from)] = Find(to);
            }
            else if ((leftover.Contains(from) && inFeature.Contains(to)) || (leftover.Contains(to) && inFeature.Contains(from)))
            {
                toFeature.Add(link.Kind.ToString());
                nearFeature.Add(leftover.Contains(from) ? from : to);
            }

            if (unused.Contains(to) && facts.ContainsKey(from))
            {
                unusedKinds.Add(link.Kind.ToString());
                unusedLinked.Add(to);
            }
        }

        List<IReadOnlyList<string>> components = leftover.GroupBy(Find, StringComparer.Ordinal).Select(g => g.ToList()).Where(g => g.Count > 1)
            .Select(g => (IReadOnlyList<string>)[.. g.Select(names.File).OrderBy(Number)])
            .OrderByDescending(g => g.Count).ThenBy(g => Number(g[0])).ToList();
        List<ReportSlice> featureReported = reported.Where(s => s.Kind == nameof(SliceKind.Feature)).ToList();
        List<ChangedFileFacts> leftoverFacts = leftover.Select(p => facts[p]).ToList();

        return new ReportDiagnostics
        {
            ByGroup = groups,
            OutsideFeatureShare = totalOpen == 0 ? 0 : Math.Round((double)leftover.Sum(Open) / totalOpen, 3),
            LeftoverByExtension = Totals(leftoverFacts, f => ReportAllowlist.ExtensionOf(f.Path)),
            LeftoverByRole = Totals(leftoverFacts, f => Slicer.Role(graph.Index, f.Path).ToString()),
            FeatureSlices = featureReported.Count,
            OneFileSlices = featureReported.Count(s => s.FileCount == 1),
            OversizeThreshold = oversize,
            OversizeSlices = featureReported.Count(s => s.FileCount > oversize),
            LargestSliceFiles = featureReported.Count == 0 ? 0 : featureReported.Max(s => s.FileCount),
            TestSeededSlices = features.Count(s => s.Seed == SeedKind.TestOnly),
            RepeatedFiles = placements.Count,
            ExtraPlacements = placements.Sum(g => g.Count() - 1),
            RepeatedOpenLines = placements.Sum(g => (g.Count() - 1) * Open(g.Key)),
            LeftoverLinks = new ReportLeftoverLinks
            {
                LeftoverFiles = leftover.Count,
                AmongLeftoversByKind = Counts(among),
                ToFeatureByKind = Counts(toFeature),
                FilesLinkedToFeature = nearFeature.Count,
                FilesLinkedOnlyToLeftovers = nearLeftover.Except(nearFeature).Count(),
                OpenLinesInLinkedFiles = nearFeature.Union(nearLeftover).Sum(Open),
                Groups = components,
            },
            UnusedButLinkedFromChanged = unusedLinked.Count,
            UnusedButLinkedByKind = Counts(unusedKinds),
            SectionFiles = Counts(reported.SelectMany(s => s.Files.Where(f => f.Section.Length > 0)
                .Select(f => s.Sections.FirstOrDefault(x => x.Section == f.Section)?.Kind ?? "Other"))),
        };
    }

    // ---------------------------------------------------------------- summary

    private static List<string> SummaryOf(SlicingReport r)
    {
        string Line(int template, params object[] args) => string.Format(CultureInfo.InvariantCulture, SummaryTemplates[template], args);
        ReportDiagnostics d = r.Diagnostics;
        int Group(string kind) => d.ByGroup.TryGetValue(kind, out ReportCount? c) ? c.OpenLines : 0;
        List<string> lines = new List<string>
        {
            Line(0),
            Line(1, r.Change.Files, r.Change.ChangedLines, r.Change.OpenLines, r.Change.FoldedLines),
            r.Outcome.FellBack ? Line(3, r.Outcome.FallbackClass) : Line(2, r.Slices.Count, d.FeatureSlices),
        };

        if (!r.Outcome.FellBack)
        {
            lines.Add(Line(4, Math.Round(d.OutsideFeatureShare * 100, 1), Group(nameof(SliceKind.Shared)), Group(nameof(SliceKind.UnlinkedUsed)), Group(nameof(SliceKind.UnlinkedUnused)),
                Group(nameof(SliceKind.Deleted)), Group(nameof(SliceKind.MechanicalOnly)), Group(nameof(SliceKind.Group)), Group(nameof(SliceKind.Supporting))));
            lines.Add(Line(5, d.FeatureSlices, d.OneFileSlices, d.OversizeThreshold, d.OversizeSlices, d.TestSeededSlices, d.LargestSliceFiles));
            lines.Add(Line(6, d.RepeatedFiles, d.RepeatedOpenLines));
            lines.Add(Line(7, d.LeftoverLinks.LeftoverFiles, d.LeftoverLinks.FilesLinkedToFeature, d.LeftoverLinks.FilesLinkedOnlyToLeftovers, d.LeftoverLinks.Groups.Count));
            lines.Add(Line(8, d.UnusedButLinkedFromChanged));
        }

        lines.Add(Line(9, r.Change.NotIndexedByExtension.Values.Sum()));
        lines.Add(Line(10, r.Timings.IndexMs, r.Timings.LinksMs, r.Timings.SlicingMs, r.Timings.TotalMs, r.Timings.FromCache ? SummaryTemplates[11] : ""));
        ReportConventions c = r.Conventions;
        lines.Add(Line(12, r.Repository.Files, c.Pages, c.Partials, c.ViewComponentClasses + c.ViewComponentViews, c.TagHelperClasses, c.Layouts, c.Areas, c.Scripts.Scripts));
        ReportSymbols s = r.Symbols;
        lines.Add(s.Status == "Ready"
            ? Line(13, s.Projects, s.Files, s.All.SourcePercent, s.All.MetadataPercent, s.All.UnresolvedPercent, s.RepositoryNamed.UnresolvedPercent, s.PackagesFound, s.PackagesMissing)
            : Line(14, s.Status));
        if (s.Markup.Status == "Ready")
        {
            ReportMarkup m = s.Markup;
            lines.Add(Line(15, m.Views, m.ViewsProjected, m.Scripts, m.Stylesheets, m.Links.Sum(l => l.Resolved), m.Links.Sum(l => l.Ambiguous), m.Links.Sum(l => l.Unresolved),
                m.RazorIdentifiers.SourcePercent, m.RazorIdentifiers.MetadataPercent, m.RazorIdentifiers.UnresolvedPercent));
        }

        return lines;
    }

    // ---------------------------------------------------------------- symbols

    private static ReportSymbols SymbolsOf(SlicingReportInput input, Pseudonyms names, Random random)
    {
        if (input.Symbols is not { } survey)
        {
            return new ReportSymbols { Status = input.SymbolsStatus is "NotAvailable" ? "NotAvailable" : "NotLoaded" };
        }

        static ReportResolution Resolution(Symbols.ResolutionCounts c) => new()
        {
            Identifiers = c.Identifiers,
            SourcePercent = Math.Round(c.SourceShare * 100, 1),
            MetadataPercent = Math.Round(c.MetadataShare * 100, 1),
            UnresolvedPercent = Math.Round(c.UnresolvedShare * 100, 1),
        };

        static string NoteClass(string note) => note switch
        {
            _ when note.Contains("stand", StringComparison.Ordinal) => "FrameworkStandIn",
            _ when note.Contains("isn't installed", StringComparison.Ordinal) => "PackMissing",
            _ when note.Contains("under no project", StringComparison.Ordinal) => "NoProject",
            _ => "Other",
        };

        // Stand-ins in a shuffled order, so the numbering says nothing about the projects' names or paths.
        List<int> numbers = Enumerable.Range(1, survey.Projects.Count + survey.Skipped.Count).OrderBy(_ => random.Next()).ToList();
        List<ReportSymbolProject> projects = survey.Projects.Select((p, i) => new ReportSymbolProject
        {
            Project = names.Add($"P{numbers[i]}"),
            Kind = p.Project.IsFallback ? "Fallback" : p.Project.File.Sdk.ToString(),
            Framework = p.Project.File.Framework.Family.ToString(),
            FrameworkVersion = p.Project.File.Framework.IsKnown ? p.Project.File.Framework.Version.ToString(p.Project.File.Framework.Version.Build > 0 ? 3 : 2) : "",
            Files = p.Project.Documents,
            FilesBound = p.FilesBound,
            ProjectReferences = p.Project.ProjectReferences,
            PackageReferences = p.Project.File.Packages.Count,
            PackagesFound = p.Project.PackagesFound.Count,
            PackagesMissing = p.Project.PackagesMissing.Count,
            PackagesOtherVersion = p.Project.PackagesOtherVersion.Count,
            Assemblies = p.Project.AssembliesFound,
            AssembliesMissing = p.Project.AssembliesMissing.Count,
            Notes = [.. p.Project.Notes.Select(NoteClass).Distinct(StringComparer.Ordinal)],
            All = Resolution(p.All),
            RepositoryNamed = Resolution(p.RepositoryNamed),
            BindMs = (long)p.BindTime.TotalMilliseconds,
        }).OrderBy(p => Number(p.Project)).ToList();
        List<ReportSkippedProject> skipped = survey.Skipped.Select((s, i) => new ReportSkippedProject
        {
            Project = names.Add($"P{numbers[survey.Projects.Count + i]}"),
            Reason = s.Reason.Contains("valid XML", StringComparison.Ordinal) ? "InvalidXml" : s.Reason.Contains("couldn't be read", StringComparison.Ordinal) ? "Unreadable" : "Other",
        }).OrderBy(p => Number(p.Project)).ToList();

        IReadOnlyList<double> times = survey.FileBindMilliseconds;
        return new ReportSymbols
        {
            Status = "Ready",
            BuildMs = (long)survey.Stats.Total.TotalMilliseconds,
            ReadMs = (long)survey.Stats.ReadTime.TotalMilliseconds,
            SurveyMs = (long)survey.Total.TotalMilliseconds,
            Sampled = survey.Sampled,
            Files = survey.Stats.Files,
            FilesBound = survey.Projects.Sum(p => p.FilesBound),
            SkippedLargeFiles = survey.Stats.SkippedLargeFiles,
            Projects = survey.Projects.Count,
            PackagesFound = survey.Stats.PackagesFound,
            PackagesMissing = survey.Stats.PackagesMissing,
            FileBindMedianMs = times.Count == 0 ? 0 : Math.Round(times[times.Count / 2], 1),
            FileBindP95Ms = times.Count == 0 ? 0 : Math.Round(times[Math.Min(times.Count - 1, (int)(times.Count * 0.95))], 1),
            FileBindMaxMs = times.Count == 0 ? 0 : Math.Round(times[^1], 1),
            All = Resolution(survey.All),
            RepositoryNamed = Resolution(survey.RepositoryNamed),
            ProjectList = projects,
            Skipped = skipped,
            Markup = survey.Markup is { } markup ? new ReportMarkup
            {
                Status = "Ready",
                BuildMs = (long)markup.Links.BuildTime.TotalMilliseconds,
                SurveyMs = (long)markup.SurveyTime.TotalMilliseconds,
                Views = markup.Links.Views,
                ViewsProjected = markup.Links.ViewsProjected,
                Scripts = markup.Links.Scripts,
                ScriptsParsed = markup.Links.ScriptsParsed,
                Stylesheets = markup.Links.Stylesheets,
                Unreadable = markup.Links.Problems.Count,
                Links = [.. markup.Links.Links.OrderBy(kv => kv.Key, StringComparer.Ordinal)
                    .Select(kv => new ReportLinkKind { Kind = kv.Key, Resolved = kv.Value.Resolved, Ambiguous = kv.Value.Ambiguous, Unresolved = kv.Value.Unresolved })],
                RazorIdentifiers = Resolution(markup.RazorIdentifiers),
            } : new ReportMarkup(),
        };
    }

    // ---------------------------------------------------------------- helpers

    /// <summary>The class of a possible link's reason, from the resolver's fixed wording (the names in it are dropped).</summary>
    public static string PossibleClass(string reason) => reason switch
    {
        _ when reason.Contains(" implementations: ", StringComparison.Ordinal) => "SeveralImplementations",
        _ when reason.EndsWith(" may be one of them", StringComparison.Ordinal) => "InjectedCollection",
        _ when reason.Contains(" links to a page built from ", StringComparison.Ordinal) => "PageLinkBuiltAtRunTime",
        _ when reason.Contains(" calls a URL built at run time ", StringComparison.Ordinal) => "UrlBuiltAtRunTime",
        _ when reason.Contains(", too many to tie ", StringComparison.Ordinal) => "IdInManyViews",
        _ when reason.Contains(" views: ", StringComparison.Ordinal) => "IdInFewViews",
        _ when reason.Contains(", which no page loading it resolves", StringComparison.Ordinal) => "UnresolvedHandlerUrl",
        _ => "Other",
    };

    /// <summary>The class of a fallback, from the slicer's and the engine's fixed wording.</summary>
    public static string FallbackClass(string? reason) => reason switch
    {
        null => "Other",
        _ when reason.StartsWith("No changed page", StringComparison.Ordinal) => "NoEntryPoint",
        _ when reason.Contains("took longer than", StringComparison.Ordinal) => "OverBudget",
        _ when reason.Contains("failed while", StringComparison.Ordinal) => "Failed",
        _ => "Other",
    };

    private static string? AreaOf(string path)
    {
        string[] segments = path.Split('/');
        int at = Array.IndexOf(segments, "Areas");
        return at >= 0 && at < segments.Length - 2 ? segments[at + 1] : null;
    }

    private static string Stem(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        string extension = ReportAllowlist.ExtensionOf(path);
        return extension.StartsWith('.') && name.EndsWith(extension, StringComparison.OrdinalIgnoreCase) ? name[..^extension.Length] : Path.GetFileNameWithoutExtension(name);
    }

    /// <summary>"F12" → 12, for ordering stand-ins by number.</summary>
    private static int Number(string standIn) => int.TryParse(standIn.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : int.MaxValue;

    private static string Bucket(int count, int[] starts)
    {
        for (int i = starts.Length - 1; i >= 0; i--)
        {
            if (count >= starts[i])
            {
                bool last = i == starts.Length - 1;
                int end = last ? 0 : starts[i + 1] - 1;
                return last ? $"{starts[i]}+" : end == starts[i] ? $"{starts[i]}" : $"{starts[i]}-{end}";
            }
        }

        return count.ToString(CultureInfo.InvariantCulture);
    }

    private static SortedDictionary<string, int> Counts(IEnumerable<string> keys)
    {
        SortedDictionary<string, int> counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        foreach (string key in keys)
        {
            counts[key] = counts.GetValueOrDefault(key) + 1;
        }

        return counts;
    }

    private static ReportCount Total(IEnumerable<ChangedFileFacts> files)
    {
        List<ChangedFileFacts> list = files.ToList();
        return new ReportCount { Files = list.Count, ChangedLines = list.Sum(f => f.ChangedLines), OpenLines = list.Sum(f => f.OpenLines) };
    }

    private static SortedDictionary<string, ReportCount> Totals(IEnumerable<ChangedFileFacts> files, Func<ChangedFileFacts, string> key) =>
        new(files.GroupBy(key).ToDictionary(g => g.Key, g => Total(g), StringComparer.Ordinal), StringComparer.Ordinal);

    internal static string Camel(string name) => name.Length == 0 ? name : char.ToLowerInvariant(name[0]) + name[1..];

    private static HashSet<string> BuildVocabulary()
    {
        HashSet<string> words = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void Add(string text) => words.UnionWith(ReportAllowlist.TokensOf(text));
        foreach (string word in Words.Concat(SummaryTemplates))
        {
            Add(word);
        }

        foreach (Type type in new[] { typeof(EdgeKind), typeof(SliceKind), typeof(SeedKind), typeof(NodeRole), typeof(FileChangeKind) })
        {
            foreach (string name in Enum.GetNames(type))
            {
                Add(name);
            }
        }

        // The report's own field names, and the slicer's (an unknown slice or file field is reported by its name).
        IEnumerable<Type> reportTypes = typeof(SlicingReport).Assembly.GetTypes().Where(t => t.Namespace == typeof(SlicingReport).Namespace && t.Name.StartsWith("Report", StringComparison.Ordinal));
        foreach (Type type in reportTypes.Append(typeof(SlicingReport)).Append(typeof(Domain.Slice)).Append(typeof(SliceFile)))
        {
            foreach (PropertyInfo property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
            {
                Add(property.Name);
            }
        }

        Add(SlicingReport.FormatName);
        Add(Slicer.Version);
        return words;
    }

    [GeneratedRegex(@"^used by \d+ slices$")]
    private static partial Regex UsedBySlices();

    [GeneratedRegex(@"@section\s+Scripts\b")]
    private static partial Regex SectionScripts();
}
