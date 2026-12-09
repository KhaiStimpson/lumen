namespace Lumen.Roslyn.Symbols;

/// <summary>
/// What a project file says, read as XML only (no MSBuild evaluation). Properties come from every
/// <c>Directory.Build.props</c> above the project (outermost first), files it imports from the repository, then the
/// project itself; conditions are evaluated for a Debug build of the chosen target framework where they are simple
/// comparisons, and taken as true otherwise.
/// </summary>
public sealed record ProjectFile
{
    /// <summary>Repository-relative path with '/' separators.</summary>
    public required string Path { get; init; }

    public string Directory => RepoPath.DirectoryOf(Path);

    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);

    public string AssemblyName { get; init; } = "";

    public ProjectSdk Sdk { get; init; }

    /// <summary>Every framework the project targets; <see cref="Framework"/> is the one symbols are read for.</summary>
    public IReadOnlyList<TargetFramework> Frameworks { get; init; } = [];

    public TargetFramework Framework { get; init; } = TargetFramework.Unknown;

    public bool ImplicitUsings { get; init; }

    public IReadOnlyList<UsingItem> Usings { get; init; } = [];

    public IReadOnlyList<string> RemovedUsings { get; init; } = [];

    public IReadOnlyList<string> ProjectReferences { get; init; } = [];

    public IReadOnlyList<PackageRequest> Packages { get; init; } = [];

    /// <summary>Microsoft.AspNetCore.App, Microsoft.WindowsDesktop.App… (the SDK's own are added from <see cref="Sdk"/>).</summary>
    public IReadOnlyList<string> FrameworkReferences { get; init; } = [];

    public bool UseWpf { get; init; }

    public bool UseWindowsForms { get; init; }

    public IReadOnlyList<string> DefineConstants { get; init; } = [];

    public string LangVersion { get; init; } = "";

    public string Nullable { get; init; } = "";

    public bool AllowUnsafeBlocks { get; init; }

    public string OutputType { get; init; } = "";

    public IReadOnlyList<string> InternalsVisibleTo { get; init; } = [];

    /// <summary>False when the project lists its own Compile items (old-style projects, or EnableDefaultCompileItems=false).</summary>
    public bool DefaultCompileItems { get; init; } = true;

    /// <summary>Compile Include patterns, repository-relative (globs allowed).</summary>
    public IReadOnlyList<string> CompileIncludes { get; init; } = [];

    /// <summary>Compile Remove patterns and DefaultItemExcludes, repository-relative (globs allowed).</summary>
    public IReadOnlyList<string> CompileRemoves { get; init; } = [];

    /// <summary>Old-style Reference items.</summary>
    public IReadOnlyList<AssemblyReferenceItem> References { get; init; } = [];

    /// <summary>Why the project can't be used, when it can't (unreadable XML).</summary>
    public string? Problem { get; init; }

    public bool IsExecutable => OutputType.Equals("Exe", StringComparison.OrdinalIgnoreCase) || OutputType.Equals("WinExe", StringComparison.OrdinalIgnoreCase)
        || (OutputType.Length == 0 && Sdk is ProjectSdk.Web or ProjectSdk.Worker or ProjectSdk.BlazorWebAssembly);
}
