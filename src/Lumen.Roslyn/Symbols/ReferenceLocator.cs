using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Lumen.Roslyn.Symbols;

/// <summary>Reference assemblies chosen for one project: their paths, simple names, and a note when a fallback was used.</summary>
public sealed record FrameworkAssemblies(IReadOnlyList<string> Paths, string? Note)
{
    public static readonly FrameworkAssemblies None = new([], "no reference assemblies were found");

    public IReadOnlySet<string> Names { get; } = Paths.Select(Path.GetFileNameWithoutExtension).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Finds framework reference assemblies on this machine, never downloading anything: the .NET SDK's reference packs
/// (<c>dotnet/packs/*.Ref</c>), the .NET Framework reference assemblies (<c>Reference Assemblies\Microsoft\Framework</c>)
/// and, failing those, the reference-assembly packages in the NuGet cache.
/// </summary>
public sealed class ReferenceLocator
{
    private readonly ConcurrentDictionary<string, FrameworkAssemblies> _cache = new(StringComparer.OrdinalIgnoreCase);

    public ReferenceLocator(string? dotnetRoot = null, string? nugetRoot = null, string? netFrameworkRoot = null)
    {
        DotnetRoot = dotnetRoot ?? FindDotnetRoot();
        NuGetRoot = nugetRoot ?? FindNuGetRoot();
        NetFrameworkRoot = netFrameworkRoot ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Reference Assemblies", "Microsoft", "Framework", ".NETFramework");
    }

    public static ReferenceLocator Default { get; } = new();

    public string DotnetRoot { get; }

    /// <summary>The global packages folder: NUGET_PACKAGES, else ~/.nuget/packages.</summary>
    public string NuGetRoot { get; }

    public string NetFrameworkRoot { get; }

    /// <summary>
    /// The framework assemblies a project compiles against: Microsoft.NETCore.App plus <paramref name="frameworkNames"/>
    /// (Microsoft.AspNetCore.App, Microsoft.WindowsDesktop.App) for .NET; the reference assemblies and facades for
    /// .NET Framework; NETStandard.Library for .NET Standard. Falls back to the newest installed .NET with a note.
    /// </summary>
    public FrameworkAssemblies Framework(TargetFramework framework, IEnumerable<string> frameworkNames)
    {
        List<string> names = frameworkNames.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
        string key = framework.Moniker + "|" + string.Join(';', names);
        return _cache.GetOrAdd(key, _ => Locate(framework, names));
    }

    private FrameworkAssemblies Locate(TargetFramework framework, List<string> frameworkNames)
    {
        switch (framework.Family)
        {
            case FrameworkFamily.NetCore:
                return NetCore(framework, frameworkNames);
            case FrameworkFamily.NetStandard:
                if (NetStandard(framework) is { } standard)
                {
                    return standard;
                }

                break;
            case FrameworkFamily.NetFramework:
                if (NetFramework(framework) is { } desktop)
                {
                    return desktop;
                }

                FrameworkAssemblies fallback = NetCore(Newest() ?? new TargetFramework(FrameworkFamily.NetCore, new Version(10, 0)), []);
                return fallback with { Note = $"the .NET Framework {framework.Version} reference assemblies aren't installed, so .NET reference assemblies stand in" };
        }

        FrameworkAssemblies newest = NetCore(Newest() ?? new TargetFramework(FrameworkFamily.NetCore, new Version(10, 0)), frameworkNames);
        return newest with { Note = framework.IsKnown ? $"no reference assemblies for {framework} were found, so the newest .NET stands in" : "the target framework couldn't be read, so the newest .NET stands in" };
    }

    /// <summary>The newest .NET whose Microsoft.NETCore.App reference pack is installed.</summary>
    public TargetFramework? Newest()
    {
        string pack = Path.Combine(DotnetRoot, "packs", "Microsoft.NETCore.App.Ref");
        if (!Directory.Exists(pack))
        {
            return null;
        }

        return Directory.GetDirectories(pack)
            .SelectMany(v => Directory.Exists(Path.Combine(v, "ref")) ? Directory.GetDirectories(Path.Combine(v, "ref")) : [])
            .Select(d => TargetFramework.Parse(Path.GetFileName(d)))
            .Where(f => f.Family == FrameworkFamily.NetCore)
            .OrderByDescending(f => f.Version)
            .FirstOrDefault();
    }

    private FrameworkAssemblies NetCore(TargetFramework framework, List<string> frameworkNames)
    {
        List<string> paths = new List<string>();
        string? note = null;
        foreach (string name in frameworkNames.Prepend("Microsoft.NETCore.App").Distinct(StringComparer.OrdinalIgnoreCase))
        {
            (string? folder, TargetFramework? used) = PackFolder(name + ".Ref", framework);
            if (folder is null)
            {
                note ??= $"the {name} reference pack isn't installed";
                continue;
            }

            if (used is not null && used.Version != framework.Version)
            {
                note ??= $"the {framework} reference pack isn't installed, so {used} stands in";
            }

            paths.AddRange(Directory.GetFiles(folder, "*.dll"));
        }

        return paths.Count == 0 ? FrameworkAssemblies.None : new FrameworkAssemblies(Dedupe(paths), note);
    }

    /// <summary>The ref folder of a pack for this framework: the exact version, else the nearest newer, else the newest.</summary>
    private (string? Folder, TargetFramework? Used) PackFolder(string pack, TargetFramework framework)
    {
        // A FrameworkReference's name comes from the project file under review: only a plain name is a folder here.
        if (!NuGetCache.IsPackageId(pack))
        {
            return (null, null);
        }

        string root = Path.Combine(DotnetRoot, "packs", pack);
        if (!Directory.Exists(root))
        {
            return (null, null);
        }

        List<(string Folder, TargetFramework Framework, Version PackVersion)> candidates = Directory.GetDirectories(root)
            .Select(v => (VersionFolder: v, PackVersion: Version.TryParse(Path.GetFileName(v).Split('-')[0], out Version? pv) ? pv : new Version(0, 0)))
            .SelectMany(v => Directory.Exists(Path.Combine(v.VersionFolder, "ref"))
                ? Directory.GetDirectories(Path.Combine(v.VersionFolder, "ref")).Select(d => (Folder: d, Framework: TargetFramework.Parse(Path.GetFileName(d)), v.PackVersion))
                : [])
            .Where(c => c.Framework.IsKnown)
            .ToList();
        if (candidates.Count == 0)
        {
            return (null, null);
        }

        (string Folder, TargetFramework Framework, Version PackVersion) exact = candidates.Where(c => c.Framework.Version == framework.Version).OrderByDescending(c => c.PackVersion).FirstOrDefault();
        if (exact.Folder is not null)
        {
            return (exact.Folder, exact.Framework);
        }

        (string Folder, TargetFramework Framework, Version PackVersion) newer = candidates.Where(c => c.Framework.Version > framework.Version).OrderBy(c => c.Framework.Version).ThenByDescending(c => c.PackVersion).FirstOrDefault();
        (string Folder, TargetFramework Framework, Version PackVersion) chosen = newer.Folder is not null ? newer : candidates.OrderByDescending(c => c.Framework.Version).ThenByDescending(c => c.PackVersion).First();
        return (chosen.Folder, chosen.Framework);
    }

    private FrameworkAssemblies? NetStandard(TargetFramework framework)
    {
        if (framework.Version >= new Version(2, 1))
        {
            (string? folder, TargetFramework? _) = PackFolder("NETStandard.Library.Ref", framework);
            if (folder is not null)
            {
                return new FrameworkAssemblies(Directory.GetFiles(folder, "*.dll"), null);
            }
        }

        // netstandard2.0 and earlier: the NETStandard.Library package's build/netstandard2.0/ref folder.
        string package = Path.Combine(NuGetRoot, "netstandard.library");
        if (Directory.Exists(package))
        {
            string? refFolder = Directory.GetDirectories(package)
                .Select(v => Path.Combine(v, "build", "netstandard2.0", "ref"))
                .Where(Directory.Exists)
                .OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();
            if (refFolder is not null)
            {
                return new FrameworkAssemblies(Directory.GetFiles(refFolder, "*.dll"), framework.Version < new Version(2, 0) ? $".NET Standard 2.0 stands in for {framework}" : null);
            }
        }

        (string? standard21, TargetFramework? _) = PackFolder("NETStandard.Library.Ref", new TargetFramework(FrameworkFamily.NetStandard, new Version(2, 1)));
        return standard21 is null ? null : new FrameworkAssemblies(Directory.GetFiles(standard21, "*.dll"), $".NET Standard 2.1 stands in for {framework}");
    }

    private FrameworkAssemblies? NetFramework(TargetFramework framework)
    {
        foreach (string folder in NetFrameworkFolders(framework))
        {
            string facades = Path.Combine(folder, "Facades");
            List<string> paths = Directory.GetFiles(folder, "*.dll").Concat(Directory.Exists(facades) ? Directory.GetFiles(facades, "*.dll") : []).ToList();
            if (paths.Count > 0)
            {
                return new FrameworkAssemblies(Dedupe(paths), null);
            }
        }

        return null;
    }

    /// <summary>The folder holding .NET Framework reference assemblies for a version, from Program Files or the NuGet cache.</summary>
    public IEnumerable<string> NetFrameworkFolders(TargetFramework framework)
    {
        string version = framework.Version.Build > 0 ? framework.Version.ToString(3) : framework.Version.ToString(2);
        string installed = Path.Combine(NetFrameworkRoot, "v" + version);
        if (Directory.Exists(installed))
        {
            yield return installed;
        }

        string package = Path.Combine(NuGetRoot, "microsoft.netframework.referenceassemblies." + framework.Moniker);
        if (Directory.Exists(package))
        {
            foreach (string v in Directory.GetDirectories(package).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase))
            {
                string folder = Path.Combine(v, "build", ".NETFramework", "v" + version);
                if (Directory.Exists(folder))
                {
                    yield return folder;
                }
            }
        }
    }

    private static List<string> Dedupe(IEnumerable<string> paths) =>
        [.. paths.GroupBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).Select(g => g.First())];

    private static string FindDotnetRoot()
    {
        if (Environment.GetEnvironmentVariable("DOTNET_ROOT") is { Length: > 0 } root && Directory.Exists(Path.Combine(root, "packs")))
        {
            return root;
        }

        // The running runtime lives in <root>/shared/Microsoft.NETCore.App/<version>/.
        string runtime = RuntimeEnvironment.GetRuntimeDirectory().TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        string candidate = Path.GetFullPath(Path.Combine(runtime, "..", "..", ".."));
        if (Directory.Exists(Path.Combine(candidate, "packs")))
        {
            return candidate;
        }

        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "dotnet");
    }

    private static string FindNuGetRoot() =>
        Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } packages
            ? packages
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
}
