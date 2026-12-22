using System.Collections.Concurrent;
using Lumen.Code.Symbols;
using static Lumen.Code.Slicing.Links.StyleEdges;

namespace Lumen.Code.TypeScript.Modules;

/// <summary>
/// Finds the file a specifier names, as Vite and TypeScript would, among the files of one commit. Nothing is installed or
/// run, so of the packages only the repository's own name a file here, and only a path that is in the commit is ever an answer.
/// </summary>
/// <param name="paths">Every file of the commit.</param>
/// <param name="configs">The texts of its <see cref="IsConfig"/> files.</param>
internal sealed class ModuleResolver(IReadOnlySet<string> paths, IReadOnlyDictionary<string, string> configs)
{
    private static readonly string[] TsConfigNames = ["tsconfig.json", "jsconfig.json"];

    private static readonly string[] ViteConfigNames = ["vite.config.ts", "vite.config.mts", "vite.config.cts", "vite.config.js", "vite.config.mjs", "vite.config.cjs"];

    private static readonly string[] Extensions = [".ts", ".tsx", ".js", ".jsx", ".mts", ".cts", ".mjs", ".cjs", ".d.ts", ".json"];

    // What a written extension may stand for: TypeScript has the output's name in the import and the source on disk.
    private static readonly Dictionary<string, string[]> Sources = new(StringComparer.Ordinal)
    {
        [".js"] = [".ts", ".tsx"],
        [".jsx"] = [".tsx"],
        [".mjs"] = [".mts"],
        [".cjs"] = [".cts"],
    };

    private static readonly Dictionary<string, string> Declarations = new(StringComparer.Ordinal)
    {
        [".js"] = ".d.ts",
        [".jsx"] = ".d.ts",
        [".mjs"] = ".d.mts",
        [".cjs"] = ".d.cts",
    };

    private readonly TsConfigReader _tsConfigs = new(configs);
    private readonly Lazy<WorkspacePackages> _packages = new(() => new WorkspacePackages(configs));
    private readonly ConcurrentDictionary<string, IReadOnlyList<TsConfig>> _tsConfigsByFile = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ViteRoot?> _viteByFolder = new(StringComparer.Ordinal);

    /// <summary>
    /// Files to hand to a resolver: they say where specifiers lead. A config that others extend may have any name, so it is
    /// known by its folder when that is called what such folders are.
    /// </summary>
    public static bool IsConfig(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        return ViteConfigNames.Contains(name) || name == "package.json" || (name.EndsWith(".json", StringComparison.Ordinal)
            && (name.StartsWith("tsconfig", StringComparison.Ordinal) || name.StartsWith("jsconfig", StringComparison.Ordinal)
                || path.Split('/')[..^1].Any(f => f is "tsconfig" or "tsconfigs" or "typescript-config")));
    }

    /// <summary>The file <paramref name="specifier"/> names in <paramref name="from"/>, or null.</summary>
    public string? Resolve(string from, string specifier, CancellationToken cancellationToken = default)
    {
        // Vite's "./logo.svg?react" and "./worker?worker" name the file before the question mark.
        string clean = specifier.Split('?')[0];
        string folder = RepoPath.DirectoryOf(from);
        if (clean.Length == 0)
        {
            return null;
        }

        // Vite puts its aliases before all else, relative paths included, and doesn't look further when the file isn't there.
        ViteRoot? vite = ViteFor(folder, cancellationToken);
        if (vite is not null && vite.Aliases.FirstOrDefault(a => a.Match(clean) is not null) is { } alias)
        {
            return Target(alias, clean);
        }

        if (clean is "." or ".." || clean.StartsWith("./", StringComparison.Ordinal) || clean.StartsWith("../", StringComparison.Ordinal))
        {
            return File(Join(folder, clean), clean.EndsWith('/') || clean is "." or "..");
        }

        // Projects that both cover the file and disagree leave it open.
        string[] found = [.. TsConfigsFor(from, folder).Select(c => ByConfig(c, clean)).OfType<string>().Distinct(StringComparer.Ordinal).Take(2)];
        if (found.Length > 0)
        {
            return found is [string only] ? only : null;
        }

        // "/src/main.tsx" and "/logo.svg": from Vite's root, then its public folder.
        if (clean.StartsWith('/'))
        {
            return vite is null ? null : File(Join(vite.Folder, clean)) ?? File(Join(vite.Folder, "public" + clean));
        }

        return _packages.Value.Resolve(clean, p => File(p));
    }

    private string? ByConfig(TsConfig config, string specifier)
    {
        // TypeScript takes the most specific pattern that matches.
        PathAlias? alias = config.Paths.Where(a => a.Match(specifier) is not null).OrderByDescending(a => a.Suffix is null).ThenByDescending(a => a.Pattern.Length).FirstOrDefault();
        return (alias is null ? null : Target(alias, specifier)) ?? (config.BaseUrl is { } baseUrl && !specifier.StartsWith('/') ? File(Join(baseUrl, specifier)) : null);
    }

    private string? Target(PathAlias alias, string specifier)
    {
        string? matched = alias.Match(specifier);

        // Neither tool allows a second "*", and filling in many could take all the memory there is.
        return alias.Targets.Where(t => t.Count(c => c == '*') <= 1).Select(t => File(Join("", t.Replace("*", matched, StringComparison.Ordinal)))).FirstOrDefault(f => f is not null);
    }

    /// <summary>The file at <paramref name="path"/> as written, with an extension added, or the index file of the folder it is.</summary>
    private string? File(string? path, bool isFolder = false)
    {
        if (path is null)
        {
            return null;
        }

        if (!isFolder && AsFile(path) is { } file)
        {
            return file;
        }

        string index = path.Length == 0 ? "index" : path + "/index";
        return Extensions.Select(e => index + e).FirstOrDefault(paths.Contains);
    }

    private string? AsFile(string path)
    {
        // Source before its output, and code before its types.
        string extension = Path.GetExtension(path);
        string stem = path[..^extension.Length];
        return Sources.GetValueOrDefault(extension, []).Select(e => stem + e)
            .Append(path)
            .Concat(Declarations.TryGetValue(extension, out string? declaration) ? [stem + declaration] : [])
            .Concat(Extensions.Select(e => path + e))
            .FirstOrDefault(paths.Contains);
    }

    /// <summary>
    /// The nearest config above a file. One that covers nothing itself and only lists projects (as Vite's template has it)
    /// leaves the file to those that cover it; when none does, it is still the best there is.
    /// </summary>
    private IReadOnlyList<TsConfig> TsConfigsFor(string file, string folder) => _tsConfigsByFile.GetOrAdd(file, f =>
    {
        if (Nearest(folder, TsConfigNames) is not { } path)
        {
            return [];
        }

        TsConfig config = _tsConfigs.Read(path);
        TsConfig[] projects = config.Covers(f) ? [] : [.. config.References.Select(_tsConfigs.Read).Where(p => p.Covers(f))];
        return projects.Length > 0 ? projects : [config];
    });

    private ViteRoot? ViteFor(string folder, CancellationToken cancellationToken)
    {
        // Not GetOrAdd's factory: a cancelled parse must leave nothing behind, and every folder of an app shares its config.
        if (_viteByFolder.TryGetValue(folder, out ViteRoot? known))
        {
            return known;
        }

        ViteRoot? root = null;
        if (Nearest(folder, ViteConfigNames) is { } path)
        {
            string home = RepoPath.DirectoryOf(path);
            root = home == folder || !_viteByFolder.TryGetValue(home, out ViteRoot? shared) || shared is null
                ? new ViteRoot(home, ViteConfigReader.Read(path, configs[path], cancellationToken))
                : shared;
            _viteByFolder[home] = root;
        }

        _viteByFolder[folder] = root;
        return root;
    }

    private string? Nearest(string folder, string[] names)
    {
        while (true)
        {
            if (names.Select(n => folder.Length == 0 ? n : folder + "/" + n).FirstOrDefault(configs.ContainsKey) is { } found)
            {
                return found;
            }

            if (folder.Length == 0)
            {
                return null;
            }

            folder = RepoPath.DirectoryOf(folder);
        }
    }

    private sealed record ViteRoot(string Folder, IReadOnlyList<PathAlias> Aliases);
}
