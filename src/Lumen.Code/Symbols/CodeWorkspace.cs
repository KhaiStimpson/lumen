using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Navigation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;

namespace Lumen.Code.Symbols;

/// <summary>
/// A Roslyn workspace for one side of a review, built from project files read as XML: one
/// project per <c>.csproj</c>, transitive project references, SDK implicit usings and <c>&lt;Using&gt;</c> items,
/// framework reference packs for the target framework, and package assemblies from the NuGet cache. Nothing in the
/// repository is run or written. Compilations are lazy: asking about one file binds that file only.
/// </summary>
public sealed class CodeWorkspace : IDisposable
{
    public const string FallbackProjectName = "(files outside any project)";

    private readonly SolutionInfo _solution;
    private readonly Dictionary<string, List<DocumentId>> _documents;
    private readonly ConcurrentDictionary<ProjectId, Web.RazorFlavor?> _flavors = new();
    private readonly Lock _gate = new();
    private readonly Lazy<Task<Web.WebCode>> _web;
    private readonly Lazy<TsCode> _typeScript;
    private IReadOnlyList<DocumentInfo> _generated = [];
    private volatile CodeSolution _code;
    private bool _disposed;

    private CodeWorkspace(SolutionInfo solution, Dictionary<string, List<DocumentId>> documents, IReadOnlyList<WorkspaceProject> projects, IReadOnlyList<SkippedProject> skipped, WorkspaceStats stats)
    {
        _solution = solution;
        _code = Load(solution, documents, []);
        _documents = documents;
        Projects = projects;
        Skipped = skipped;
        Stats = stats;
        _web = new Lazy<Task<Web.WebCode>>(() => Task.Run(BuildWebAsync), LazyThreadSafetyMode.ExecutionAndPublication);
        _typeScript = new Lazy<TsCode>(() => new TsCode(TypeScriptTexts, AllPaths));
    }

    /// <summary>Every path of the side (the slicer's resolver needs to know a script exists even when it isn't read).</summary>
    public IReadOnlyList<string> AllPaths { get; private init; } = [];

    /// <summary>Views, WebForms pages, scripts, stylesheets and bundling configs, read with the C# and packed like it.</summary>
    public IReadOnlyDictionary<string, string> WebTexts { get; private init; } = new Dictionary<string, string>();

    /// <summary>The C# files' text, by path. It is held packed, and each read unpacks the file: ask for one at a time.</summary>
    public IReadOnlyDictionary<string, string> SourceTexts { get; private init; } = new Dictionary<string, string>();

    /// <summary>Why the views, scripts and stylesheets have no navigation, when building it failed; null otherwise.</summary>
    public string? WebProblem { get; private set; }

    /// <summary>TypeScript, TSX and JSX, and the files that say where their imports lead; packed too.</summary>
    public IReadOnlyDictionary<string, string> TypeScriptTexts { get; private init; } = new Dictionary<string, string>();

    internal bool HasTypeScript => TypeScriptTexts.Keys.Any(TypeScriptSource.IsTypeScript);

    internal TsCode TypeScript => _typeScript.Value;

    /// <summary>
    /// Starts (once) and waits for the web side: markup links, script and stylesheet names, and the views' C# projections
    /// added to their projects. Building it never fails: a problem leaves it empty and says why in <see cref="WebProblem"/>.
    /// </summary>
    public async Task<Web.WebStats> WebReadyAsync(CancellationToken cancellationToken = default) =>
        (await _web.Value.WaitAsync(cancellationToken).ConfigureAwait(false)).Stats;

    internal Task<Web.WebCode> WebAsync(CancellationToken cancellationToken) => _web.Value.WaitAsync(cancellationToken);

    /// <summary>The web side when it is built already: C# answers never wait for it.</summary>
#pragma warning disable SR5011 // Never blocks: the task has completed successfully.
    internal Web.WebCode? WebIfReady() => _web.IsValueCreated && _web.Value.IsCompletedSuccessfully ? _web.Value.Result : null;
#pragma warning restore SR5011

    private async Task<Web.WebCode> BuildWebAsync()
    {
        try
        {
            return await Web.WebCode.BuildAsync(this, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            WebProblem = $"Views, scripts and stylesheets couldn't be read for navigation ({ex.GetType().Name}: {ex.Message}).";
            return Web.WebCode.Empty;
        }
    }

    /// <summary>The project a file belongs to: the one whose folder is deepest above it, else the fallback project.</summary>
    public WorkspaceProject? ProjectFor(string path)
    {
        path = RepoPath.Normalize(path);
        return Projects.Where(p => !p.IsFallback && (p.File.Directory.Length == 0 || RepoPath.IsUnder(path, p.File.Directory)))
            .OrderByDescending(p => p.File.Directory.Length)
            .FirstOrDefault() ?? Projects.FirstOrDefault(p => p.IsFallback);
    }

    /// <summary>Which Razor a project's views are written against, from the assemblies it references; null when neither.</summary>
    internal Web.RazorFlavor? FlavorOf(ProjectId id) => _flavors.GetOrAdd(id, project =>
    {
        HashSet<string> names = Solution.GetProject(project)?.MetadataReferences.OfType<PortableExecutableReference>()
            .Select(r => Path.GetFileName(r.FilePath ?? "")).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        return names.Contains("Microsoft.AspNetCore.Mvc.Razor.dll") ? Web.RazorFlavor.AspNetCore
            : names.Contains("System.Web.Mvc.dll") ? Web.RazorFlavor.Mvc5
            : null;
    });

    /// <summary>Adds generated documents (the views' C# projections) to their projects; they never count as repository files.</summary>
    internal void AddGeneratedDocuments(IReadOnlyList<(ProjectId Project, string Path, string Text)> documents)
    {
        if (documents.Count == 0)
        {
            return;
        }

        List<DocumentInfo> generated = [.. documents.Select(d => DocumentInfo.Create(
            DocumentId.CreateNewId(d.Project, d.Path),
            Path.GetFileName(d.Path),
            loader: TextLoader.From(TextAndVersion.Create(SourceText.From(CSharpSource.Readable(d.Text), Encoding.UTF8), VersionStamp.Create(), d.Path)),
            filePath: d.Path,
            isGenerated: true))];
        lock (_gate)
        {
            _generated = [.. _generated, .. generated];
            _code.AddGenerated(generated);
        }
    }

    /// <summary>
    /// Lets go of every tree and compilation the questions so far left behind: Roslyn keeps them all, several times the size
    /// of the files. The next question parses and binds what it needs again, from the texts held here; nothing is read from
    /// git and the answers are the same. Queries under way keep the solution they started with. False when there was
    /// nothing to let go.
    /// </summary>
    public bool Trim()
    {
        lock (_gate)
        {
            // A query that waits for the views finds them in the solution it started with.
            if (_disposed || WebIfReady() is null || !_code.HasRead)
            {
                return false;
            }

            _code = Load(_solution, _documents, _generated);
            return true;
        }
    }

    private static CodeSolution Load(SolutionInfo solution, Dictionary<string, List<DocumentId>> documents, IReadOnlyList<DocumentInfo> generated)
    {
        CodeSolution code = new(documents);
        code.Add(solution);
        if (generated.Count > 0)
        {
            code.AddGenerated(generated);
        }

        return code;
    }

    /// <summary>The solution as it is now, for one query to read from start to end.</summary>
    internal CodeSolution Code => _code;

    public Solution Solution => _code.Solution;

    public Workspace Workspace => _code.Workspace;

    public IReadOnlyList<WorkspaceProject> Projects { get; }

    public IReadOnlyList<SkippedProject> Skipped { get; }

    public WorkspaceStats Stats { get; }

    public IEnumerable<string> Paths => _documents.Keys;

    public bool Contains(string path) => _documents.ContainsKey(RepoPath.Normalize(path));

    /// <summary>The document a path is read in: its own project's (the deepest project folder holding it) when it is in several.</summary>
    public Document? DocumentFor(string path) =>
        _code.DocumentFor(path);

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _code.Dispose();
        }
    }

    public static async Task<CodeWorkspace> BuildAsync(CodeFiles files, CodeWorkspaceOptions? options = null, IProgress<CodeWorkspaceProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        options ??= new CodeWorkspaceOptions();
        Stopwatch total = Stopwatch.StartNew();
        List<string> all = files.Paths.Select(RepoPath.Normalize).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        HashSet<string> allSet = new(all, StringComparer.OrdinalIgnoreCase);
        List<string> projectPaths = all.Where(p => p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) && !RepoPath.IsIgnored(p)).Order(StringComparer.Ordinal).ToList();
        List<string> buildFiles = all.Where(p => !RepoPath.IsIgnored(p) && (p.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".props", StringComparison.OrdinalIgnoreCase)
            || p.EndsWith(".targets", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".projitems", StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(p).Equals("packages.config", StringComparison.OrdinalIgnoreCase))).ToList();
        List<string> csharp = all.Where(p => p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) && !RepoPath.IsIgnored(p)).ToList();

        progress?.Report(new CodeWorkspaceProgress("reading", csharp.Count, projectPaths.Count, 0, 0));
        Stopwatch read = Stopwatch.StartNew();
        List<string> webPaths = all.Where(p => Web.WebCode.KindOf(p) is Web.WebFileKind.Razor or Web.WebFileKind.WebForms or Web.WebFileKind.Script or Web.WebFileKind.Style
            || Path.GetFileName(p).ToLowerInvariant() is "bundleconfig.json" or "compilerconfig.json").Where(p => Slicing.RepositoryIndex.IsIndexed(p)).ToList();
        IReadOnlyDictionary<string, string> buildTexts = await files.ReadAsync(buildFiles, cancellationToken).ConfigureAwait(false);
        (Dictionary<string, PackedText> sources, int skippedLarge) = Pack(await files.ReadAsync(csharp, cancellationToken).ConfigureAwait(false), options.MaxFileChars);
        (Dictionary<string, PackedText> webTexts, _) = Pack(await files.ReadAsync(webPaths, cancellationToken).ConfigureAwait(false), options.MaxFileChars);
        (Dictionary<string, PackedText> typeScript, _) = Pack(await files.ReadAsync([.. all.Where(TsCode.Reads)], cancellationToken).ConfigureAwait(false), options.MaxFileChars);
        TimeSpan readTime = read.Elapsed;
        cancellationToken.ThrowIfCancellationRequested();

        Dictionary<string, string> buildByPath = new(buildTexts.Select(kv => KeyValuePair.Create(RepoPath.Normalize(kv.Key), kv.Value)), StringComparer.OrdinalIgnoreCase);
        List<string> sourcePaths = [.. sources.Keys.Order(StringComparer.Ordinal)];

        // Project files, as XML. Most are read through the same few props files, which are parsed once for all of them.
        Dictionary<string, XDocument?> props = new(StringComparer.OrdinalIgnoreCase);
        List<ProjectFile> parsed = new();
        List<SkippedProject> skipped = new();
        foreach (string path in projectPaths)
        {
            ProjectFile project = ProjectFileReader.Read(path, p => buildByPath.GetValueOrDefault(p), allSet.Contains, props: props);
            if (project.Problem is { } problem)
            {
                skipped.Add(new SkippedProject(path, problem));
            }
            else
            {
                parsed.Add(project);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        Dictionary<string, MetadataReference> committed = await CommittedAssembliesAsync(files, parsed, allSet, cancellationToken).ConfigureAwait(false);
        Builder builder = new(options, files.RootPath, parsed, sourcePaths, buildByPath, committed);
        (SolutionInfo solution, Dictionary<string, List<DocumentId>> documents, List<WorkspaceProject> projects) = builder.Build(sources, progress, cancellationToken);
        WorkspaceStats stats = new(
            documents.Count,
            skippedLarge,
            projects.Count,
            projects.SelectMany(p => p.PackagesFound).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            projects.SelectMany(p => p.PackagesMissing).Distinct(StringComparer.OrdinalIgnoreCase).Count(),
            readTime,
            total.Elapsed);
        progress?.Report(new CodeWorkspaceProgress("ready", stats.Files, stats.Projects, stats.PackagesFound, stats.PackagesMissing));
        return new CodeWorkspace(solution, documents, projects, skipped, stats)
        {
            AllPaths = all,
            WebTexts = new PackedTexts(webTexts),
            TypeScriptTexts = new PackedTexts(typeScript),
            SourceTexts = new PackedTexts(sources),
        };
    }

    /// <summary>The files' texts packed, without the ones larger than <paramref name="maxChars"/>, and how many those are.</summary>
    private static (Dictionary<string, PackedText> Packed, int SkippedLarge) Pack(IReadOnlyDictionary<string, string> texts, int maxChars)
    {
        List<KeyValuePair<string, string>> wanted = [.. texts.Where(kv => kv.Value.Length <= maxChars)];
        PackedText[] packed = new PackedText[wanted.Count];
        Parallel.For(0, wanted.Count, AnalysisThreads.Options(), i => packed[i] = PackedText.Of(wanted[i].Value));
        Dictionary<string, PackedText> byPath = new(wanted.Count, StringComparer.Ordinal);
        for (int i = 0; i < packed.Length; i++)
        {
            byPath.Add(RepoPath.Normalize(wanted[i].Key), packed[i]);
        }

        return (byPath, texts.Count - wanted.Count);
    }

    /// <summary>
    /// The assemblies old-style projects name by hint path that the repository itself holds (a <c>lib</c> folder), read
    /// from the side's files rather than from disk, with the documentation file beside each when there is one.
    /// </summary>
    private static async Task<Dictionary<string, MetadataReference>> CommittedAssembliesAsync(CodeFiles files, List<ProjectFile> projects, HashSet<string> all, CancellationToken ct)
    {
        Dictionary<string, MetadataReference> references = new(StringComparer.OrdinalIgnoreCase);
        if (files.ReadBytesAsync is not { } read)
        {
            return references;
        }

        // The path as the repository spells it, by the hint path as the project spells it.
        Dictionary<string, string> assemblies = new(StringComparer.OrdinalIgnoreCase);
        foreach (string hint in projects.Where(p => p.Sdk == ProjectSdk.Legacy).SelectMany(p => p.References).Select(r => r.HintPath).OfType<string>())
        {
            if (all.TryGetValue(hint, out string? path))
            {
                assemblies[hint] = path;
            }
        }

        if (assemblies.Count == 0)
        {
            return references;
        }

        IEnumerable<string> documentation = assemblies.Values.Select(a => all.TryGetValue(Path.ChangeExtension(a, ".xml"), out string? xml) ? xml : null).OfType<string>();
        IReadOnlyDictionary<string, byte[]> bytes = await read([.. assemblies.Values.Concat(documentation).Distinct(StringComparer.Ordinal)], ct).ConfigureAwait(false);
        foreach ((string hint, string path) in assemblies)
        {
            if (bytes.TryGetValue(path, out byte[]? image) && image.Length > 0)
            {
                byte[]? xml = all.TryGetValue(Path.ChangeExtension(path, ".xml"), out string? beside) && bytes.TryGetValue(beside, out byte[]? text) ? text : null;
                references[hint] = MetadataReference.CreateFromImage(image, documentation: xml is null ? null : XmlDocumentationProvider.CreateFromBytes(xml), filePath: path);
            }
        }

        return references;
    }

    /// <summary>Turns project files into a solution: references, options, documents and generated global usings.</summary>
    private sealed class Builder(CodeWorkspaceOptions options, string rootPath, List<ProjectFile> projects, List<string> sources, Dictionary<string, string> buildFiles, Dictionary<string, MetadataReference> committed)
    {
        private readonly Dictionary<string, ProjectFile> _byPath = projects.ToDictionary(p => p.Path, StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, ProjectId> _ids = projects.ToDictionary(p => p.Path, _ => ProjectId.CreateNewId(), StringComparer.OrdinalIgnoreCase);
        private readonly NuGetCache _nuget = new(options.References.NuGetRoot);
        private readonly Dictionary<string, PackedTextLoader> _loaders = new(StringComparer.Ordinal);

        public (SolutionInfo Solution, Dictionary<string, List<DocumentId>> Documents, List<WorkspaceProject> Projects) Build(
            Dictionary<string, PackedText> texts,
            IProgress<CodeWorkspaceProgress>? progress,
            CancellationToken ct)
        {
            Dictionary<string, List<string>> owners = Owners();
            List<ProjectInfo> infos = new();
            Dictionary<string, List<DocumentId>> documents = new(StringComparer.OrdinalIgnoreCase);
            List<WorkspaceProject> results = new();
            int found = 0, missing = 0;
            foreach (ProjectFile project in projects)
            {
                ct.ThrowIfCancellationRequested();
                (ProjectInfo info, WorkspaceProject result) = ProjectInfoFor(project, owners.Where(o => o.Value.Contains(project.Path)).Select(o => o.Key), texts, documents);
                infos.Add(info);
                results.Add(result);
                found += result.PackagesFound.Count;
                missing += result.PackagesMissing.Count;
                progress?.Report(new CodeWorkspaceProgress("projects", sources.Count, results.Count, found, missing));
            }

            // Files under no project folder go to the fallback project; a file a project's folder holds but the project
            // leaves out (Compile Remove, an old-style project's unlisted file) isn't compiled, as with MSBuild.
            List<string> orphans = sources.Where(s => !owners.ContainsKey(s) && !projects.Any(p => RepoPath.IsUnder(s, p.Directory))).ToList();
            if (orphans.Count > 0)
            {
                (ProjectInfo info, WorkspaceProject result) = FallbackProject(orphans, texts, documents);
                infos.Add(info);
                results.Add(result);
            }

            return (SolutionInfo.Create(SolutionId.CreateNewId(), VersionStamp.Create(), projects: infos), documents, results);
        }

        /// <summary>Which projects compile each source file; the first is the file's own project (the deepest folder).</summary>
        private Dictionary<string, List<string>> Owners()
        {
            Dictionary<string, List<string>> owners = new(StringComparer.OrdinalIgnoreCase);
            void Add(string source, string project)
            {
                if (!owners.TryGetValue(source, out List<string>? list))
                {
                    owners[source] = list = [];
                }

                if (!list.Contains(project, StringComparer.OrdinalIgnoreCase))
                {
                    list.Add(project);
                }
            }

            List<ProjectFile> byDepth = projects.OrderByDescending(p => p.Directory.Length).ToList();
            foreach (ProjectFile project in projects)
            {
                List<Regex> removes = project.CompileRemoves.Select(r => RepoPath.Glob("", r)).ToList();
                bool Removed(string path) => removes.Any(r => r.IsMatch(path));
                if (project.DefaultCompileItems)
                {
                    foreach (string source in sources.Where(s => RepoPath.IsUnder(s, project.Directory)))
                    {
                        // A file in a nested project's folder belongs to that project, not this one.
                        ProjectFile deepest = byDepth.First(p => p.Directory.Length == 0 || RepoPath.IsUnder(source, p.Directory));
                        if (deepest.Path.Equals(project.Path, StringComparison.OrdinalIgnoreCase) && !Removed(source))
                        {
                            Add(source, project.Path);
                        }
                    }
                }

                foreach (string include in project.CompileIncludes)
                {
                    if (!include.Contains('*', StringComparison.Ordinal) && !include.Contains('?', StringComparison.Ordinal))
                    {
                        if (sources.BinarySearch(include, StringComparer.Ordinal) >= 0 || sources.Contains(include, StringComparer.OrdinalIgnoreCase))
                        {
                            string match = sources.First(s => s.Equals(include, StringComparison.OrdinalIgnoreCase));
                            if (!Removed(match))
                            {
                                Add(match, project.Path);
                            }
                        }

                        continue;
                    }

                    Regex glob = RepoPath.Glob("", include);
                    foreach (string source in sources.Where(s => glob.IsMatch(s) && !Removed(s)))
                    {
                        Add(source, project.Path);
                    }
                }
            }

            // Order each file's projects so its own (deepest folder) comes first.
            foreach ((string source, List<string> list) in owners)
            {
                list.Sort((a, b) =>
                {
                    int aOwn = RepoPath.IsUnder(source, _byPath[a].Directory) ? _byPath[a].Directory.Length : -1;
                    int bOwn = RepoPath.IsUnder(source, _byPath[b].Directory) ? _byPath[b].Directory.Length : -1;
                    return bOwn.CompareTo(aOwn);
                });
            }

            return owners;
        }

        /// <summary>Projects referenced directly or through other projects (MSBuild's default), never the project itself.</summary>
        private List<ProjectFile> Closure(ProjectFile project)
        {
            HashSet<string> seen = new(StringComparer.OrdinalIgnoreCase) { project.Path };
            List<ProjectFile> result = new();
            Stack<string> stack = new(project.ProjectReferences.Reverse());
            while (stack.Count > 0)
            {
                string path = stack.Pop();
                if (!seen.Add(path) || !_byPath.TryGetValue(path, out ProjectFile? referenced))
                {
                    continue;
                }

                result.Add(referenced);
                foreach (string next in referenced.ProjectReferences.Reverse())
                {
                    stack.Push(next);
                }
            }

            return result;
        }

        private static IEnumerable<string> FrameworkNames(ProjectFile project)
        {
            if (project.Sdk is ProjectSdk.Web or ProjectSdk.Razor)
            {
                yield return "Microsoft.AspNetCore.App";
            }

            if (project.UseWpf || project.UseWindowsForms)
            {
                yield return "Microsoft.WindowsDesktop.App";
            }

            foreach (string name in project.FrameworkReferences)
            {
                yield return name;
            }
        }

        private (ProjectInfo Info, WorkspaceProject Result) ProjectInfoFor(
            ProjectFile project,
            IEnumerable<string> ownedSources,
            Dictionary<string, PackedText> texts,
            Dictionary<string, List<DocumentId>> documents)
        {
            ProjectId id = _ids[project.Path];
            List<ProjectFile> closure = Closure(project);
            List<string> notes = new();
            TargetFramework framework = project.Framework;

            // Framework references flow through project references, as packages do.
            List<string> frameworkNames = FrameworkNames(project).Concat(closure.SelectMany(FrameworkNames)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            FrameworkAssemblies frameworkAssemblies = options.References.Framework(framework, frameworkNames);
            if (frameworkAssemblies.Note is { } note)
            {
                notes.Add(note);
            }

            List<PackageRequest> packageRequests = project.Packages.Concat(closure.SelectMany(p => p.Packages)).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase).ToList();
            List<string> legacyAssemblies = [], legacyMissing = [];
            List<MetadataReference> legacyCommitted = [];
            if (project.Sdk == ProjectSdk.Legacy)
            {
                (legacyAssemblies, legacyCommitted, legacyMissing) = LegacyReferences(project, frameworkAssemblies, ref packageRequests);
            }
            TargetFramework effectiveFramework = framework.IsKnown ? framework : options.References.Newest() ?? framework;
            PackageResolution packages = _nuget.Resolve(packageRequests, effectiveFramework, frameworkAssemblies.Names);

            List<MetadataReference> metadata = frameworkAssemblies.Paths.Concat(packages.Assemblies).Concat(legacyAssemblies)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => (MetadataReference)AssemblyOnDisk.At(path))
                .Concat(legacyCommitted)
                .ToList();

            List<DocumentInfo> docs = new();
            foreach (string source in ownedSources.Order(StringComparer.Ordinal))
            {
                if (!texts.TryGetValue(source, out PackedText? text))
                {
                    continue;
                }

                DocumentId documentId = DocumentId.CreateNewId(id, source);
                docs.Add(DocumentOf(documentId, source, text));
                if (!documents.TryGetValue(source, out List<DocumentId>? list))
                {
                    documents[source] = list = [];
                }

                list.Add(documentId);
            }

            docs.Add(GlobalUsings(id, project, closure));

            List<string> symbols = framework.PreprocessorSymbols().Concat(project.DefineConstants).Distinct(StringComparer.Ordinal).ToList();
            CSharpParseOptions parse = new(LanguageVersion(project.LangVersion), DocumentationMode.Parse, SourceCodeKind.Regular, symbols);
            CSharpCompilationOptions compilation = new(
                project.IsExecutable ? OutputKind.ConsoleApplication : OutputKind.DynamicallyLinkedLibrary,
                nullableContextOptions: NullableOf(project.Nullable),
                allowUnsafe: true,
                assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default);

            List<ProjectReference> projectReferences = closure.Where(p => _ids.ContainsKey(p.Path)).Select(p => new ProjectReference(_ids[p.Path])).ToList();
            ProjectInfo info = ProjectInfo.Create(
                id,
                VersionStamp.Create(),
                project.Name,
                project.AssemblyName,
                LanguageNames.CSharp,
                filePath: project.Path,
                compilationOptions: compilation,
                parseOptions: parse,
                documents: docs,
                projectReferences: projectReferences,
                metadataReferences: metadata);

            WorkspaceProject result = new()
            {
                Id = id,
                File = project,
                Documents = docs.Count - 1,
                ProjectReferences = projectReferences.Count,
                PackagesFound = packages.Found,
                PackagesMissing = packages.Missing,
                PackagesOtherVersion = packages.OtherVersion,
                AssembliesFound = metadata.Count,
                AssembliesMissing = legacyMissing,
                Notes = notes,
            };
            return (info, result);
        }

        /// <summary>
        /// An old-style project's Reference items: framework assemblies by name, hint paths when the file is on disk (a
        /// clone on this machine) or in the repository, else the package in the NuGet cache (a hint path under
        /// packages\Id.Version\, or packages.config).
        /// </summary>
        private (List<string> Assemblies, List<MetadataReference> Committed, List<string> Missing) LegacyReferences(ProjectFile project, FrameworkAssemblies framework, ref List<PackageRequest> packages)
        {
            List<string> found = new();
            List<MetadataReference> inRepository = new();
            List<string> missing = new();
            Dictionary<string, string> byName = framework.Paths.GroupBy(p => Path.GetFileNameWithoutExtension(p), StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            List<PackageRequest> extra = new();
            foreach (AssemblyReferenceItem reference in project.References)
            {
                if (byName.ContainsKey(reference.Name))
                {
                    continue;
                }

                if (reference.HintPath is { } hint)
                {
                    string onDisk = rootPath.Length > 0 ? Path.Combine(rootPath, hint.Replace('/', Path.DirectorySeparatorChar)) : "";
                    if (onDisk.Length > 0 && File.Exists(onDisk))
                    {
                        found.Add(onDisk);
                        continue;
                    }

                    if (committed.TryGetValue(hint, out MetadataReference? held))
                    {
                        inRepository.Add(held);
                        continue;
                    }

                    Match match = Regex.Match(hint, @"(?:^|/)packages/([^/]+?)\.(\d+(?:\.\d+){1,3}(?:-[^/]+)?)/(.+)$", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
                    if (match.Success && NuGetCache.IsPackageId(match.Groups[1].Value))
                    {
                        string cached = Path.Combine(options.References.NuGetRoot, match.Groups[1].Value.ToLowerInvariant(), match.Groups[2].Value.ToLowerInvariant(), match.Groups[3].Value.Replace('/', Path.DirectorySeparatorChar));
                        if (File.Exists(cached))
                        {
                            found.Add(cached);
                            continue;
                        }

                        extra.Add(new PackageRequest(match.Groups[1].Value, "[" + match.Groups[2].Value + "]"));
                        continue;
                    }
                }

                missing.Add(reference.Name);
            }

            string? config = RepoPath.Combine(project.Directory, "packages.config");
            if (config is not null && buildFiles.TryGetValue(config, out string? xml))
            {
                try
                {
                    foreach (XElement package in System.Xml.Linq.XDocument.Parse(xml).Descendants().Where(e => e.Name.LocalName == "package"))
                    {
                        if ((string?)package.Attribute("id") is { Length: > 0 } packageId)
                        {
                            extra.Add(new PackageRequest(packageId, "[" + ((string?)package.Attribute("version") ?? "") + "]"));
                        }
                    }
                }
                catch (System.Xml.XmlException)
                {
                    // A malformed package manifest contributes no packages.
                }
            }

            packages = [.. packages.Concat(extra).DistinctBy(p => p.Id, StringComparer.OrdinalIgnoreCase)];
            return (found, inRepository, missing);
        }

        private (ProjectInfo Info, WorkspaceProject Result) FallbackProject(List<string> orphans, Dictionary<string, PackedText> texts, Dictionary<string, List<DocumentId>> documents)
        {
            ProjectId id = ProjectId.CreateNewId();
            TargetFramework framework = options.References.Newest() ?? new TargetFramework(FrameworkFamily.NetCore, new Version(10, 0));
            ProjectFile file = new() { Path = "", AssemblyName = "Fallback", Sdk = ProjectSdk.Web, Framework = framework, Frameworks = [framework], ImplicitUsings = true };
            FrameworkAssemblies assemblies = options.References.Framework(framework, ["Microsoft.AspNetCore.App"]);
            List<DocumentInfo> docs = new();
            foreach (string source in orphans)
            {
                if (!texts.TryGetValue(source, out PackedText? text))
                {
                    continue;
                }

                DocumentId documentId = DocumentId.CreateNewId(id, source);
                docs.Add(DocumentOf(documentId, source, text));
                documents[source] = [documentId];
            }

            docs.Add(GlobalUsings(id, file, []));
            ProjectInfo info = ProjectInfo.Create(
                id,
                VersionStamp.Create(),
                FallbackProjectName,
                "Fallback",
                LanguageNames.CSharp,
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true, assemblyIdentityComparer: DesktopAssemblyIdentityComparer.Default),
                parseOptions: new CSharpParseOptions(Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview, DocumentationMode.Parse, SourceCodeKind.Regular, framework.PreprocessorSymbols()),
                documents: docs,
                metadataReferences: assemblies.Paths.Select(AssemblyOnDisk.At));
            return (info, new WorkspaceProject
            {
                Id = id,
                File = file,
                Documents = docs.Count - 1,
                AssembliesFound = assemblies.Paths.Count,
                IsFallback = true,
                Notes = ["these files are under no project file, so they are read against the newest .NET and ASP.NET Core"],
            });
        }

        private DocumentInfo DocumentOf(DocumentId id, string path, PackedText text) =>
            DocumentInfo.Create(
                id,
                Path.GetFileName(path),
                folders: RepoPath.DirectoryOf(path).Split('/', StringSplitOptions.RemoveEmptyEntries),
                loader: LoaderOf(path, text),
                filePath: path);

        private PackedTextLoader LoaderOf(string path, PackedText text)
        {
            if (!_loaders.TryGetValue(path, out PackedTextLoader? loader))
            {
                _loaders[path] = loader = new PackedTextLoader(text, path);
            }

            return loader;
        }

        /// <summary>What the SDK would generate: implicit usings, &lt;Using&gt; items, InternalsVisibleTo attributes.</summary>
        private static DocumentInfo GlobalUsings(ProjectId id, ProjectFile project, List<ProjectFile> closure)
        {
            List<UsingItem> usings = new();
            if (project.ImplicitUsings)
            {
                usings.AddRange(ImplicitUsings(project).Select(n => new UsingItem(n)));
            }

            usings.AddRange(project.Usings);
            HashSet<string> removed = project.RemovedUsings.ToHashSet(StringComparer.Ordinal);
            StringBuilder text = new("// <auto-generated/> Global usings and attributes the SDK would generate.\n");
            foreach (UsingItem item in usings.Where(u => !removed.Contains(u.Name)).Distinct())
            {
                text.Append(item.ToGlobalUsing()).Append('\n');
            }

            foreach (string friend in project.InternalsVisibleTo)
            {
                text.Append("[assembly: global::System.Runtime.CompilerServices.InternalsVisibleTo(\"").Append(friend.Replace("\"", "", StringComparison.Ordinal)).Append("\")]\n");
            }

            string path = (project.Directory.Length == 0 ? "" : project.Directory + "/") + "obj/" + project.Name + ".GlobalUsings.g.cs";
            return DocumentInfo.Create(
                DocumentId.CreateNewId(id, path),
                Path.GetFileName(path),
                loader: TextLoader.From(TextAndVersion.Create(SourceText.From(text.ToString(), Encoding.UTF8), VersionStamp.Create(), path)),
                filePath: path,
                isGenerated: true);
        }

        /// <summary>The implicit usings each SDK adds when ImplicitUsings is enabled.</summary>
        public static IEnumerable<string> ImplicitUsings(ProjectFile project)
        {
            string[] plain = ["System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Net.Http", "System.Threading", "System.Threading.Tasks"];
            string[] hosting = ["Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Hosting", "Microsoft.Extensions.Logging"];
            IEnumerable<string> result = plain;
            result = project.Sdk switch
            {
                ProjectSdk.Web => result.Concat(["System.Net.Http.Json", "Microsoft.AspNetCore.Builder", "Microsoft.AspNetCore.Hosting", "Microsoft.AspNetCore.Http", "Microsoft.AspNetCore.Routing"]).Concat(hosting),
                ProjectSdk.Worker => result.Concat(hosting),
                ProjectSdk.BlazorWebAssembly => result.Concat(["System.Net.Http.Json", "Microsoft.AspNetCore.Components.WebAssembly.Hosting", "Microsoft.Extensions.Configuration", "Microsoft.Extensions.DependencyInjection", "Microsoft.Extensions.Logging"]),
                _ => result,
            };

            if (project.UseWindowsForms)
            {
                result = result.Concat(["System.Drawing", "System.Windows.Forms"]);
            }

            return result.Distinct(StringComparer.Ordinal);
        }

        private static LanguageVersion LanguageVersion(string text) =>
            text.Length > 0 && LanguageVersionFacts.TryParse(text, out LanguageVersion version) ? version : Microsoft.CodeAnalysis.CSharp.LanguageVersion.Preview;

        private static NullableContextOptions NullableOf(string text) => text.ToLowerInvariant() switch
        {
            "enable" => NullableContextOptions.Enable,
            "warnings" => NullableContextOptions.Warnings,
            "annotations" => NullableContextOptions.Annotations,
            _ => NullableContextOptions.Disable,
        };
    }
}
