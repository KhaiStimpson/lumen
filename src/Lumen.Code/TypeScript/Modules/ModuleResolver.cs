using System.Collections.Concurrent;
using Lumen.Code.Symbols;
using static Lumen.Code.Slicing.Links.StyleEdges;

namespace Lumen.Code.TypeScript.Modules;

/// <summary>
/// Finds the file a specifier names, as Vite and TypeScript would, among the files of one commit. Nothing is installed or
/// run, so a package (<c>react</c>) names no file here, and only a path that is in the commit is ever an answer.
/// </summary>
/// <param name="paths">Every file of the commit.</param>
/// <param name="configs">The texts of its <see cref="IsConfig"/> files.</param>
internal sealed class ModuleResolver(IReadOnlySet<string> paths, IReadOnlyDictionary<string, string> configs)
{
    private static readonly string[] TsConfigNames = ["tsconfig.json", "jsconfig.json"];

    private static readonly string[] ViteConfigNames = ["vite.config.ts", "vite.config.mts", "vite.config.cts", "vite.config.js", "vite.config.mjs", "vite.config.cjs"];

    private static readonly string[] Extensions = [".ts", ".tsx", ".d.ts", ".js", ".jsx", ".mts", ".cts", ".mjs", ".cjs", ".json"];

    // What a written extension may stand for: TypeScript has the output's name in the import and the source on disk.
    private static readonly Dictionary<string, string[]> Sources = new(StringComparer.Ordinal)
    {
        [".js"] = [".ts", ".tsx", ".d.ts"],
        [".jsx"] = [".tsx"],
        [".mjs"] = [".mts"],
        [".cjs"] = [".cts"],
    };

    private readonly TsConfigReader _tsConfigs = new(configs);
    private readonly ConcurrentDictionary<string, IReadOnlyList<TsConfig>> _tsConfigsByFolder = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ViteRoot?> _viteByFolder = new(StringComparer.Ordinal);

    /// <summary>Files to hand to a resolver: they say where specifiers lead.</summary>
    public static bool IsConfig(string path)
    {
        string name = path[(path.LastIndexOf('/') + 1)..];
        return ViteConfigNames.Contains(name) || (name.EndsWith(".json", StringComparison.Ordinal)
            && (name.StartsWith("tsconfig", StringComparison.Ordinal) || name.StartsWith("jsconfig", StringComparison.Ordinal)));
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

        if (clean is "." or ".." || clean.StartsWith("./", StringComparison.Ordinal) || clean.StartsWith("../", StringComparison.Ordinal))
        {
            return File(Join(folder, clean), clean.EndsWith('/') || clean is "." or "..");
        }

        ViteRoot? vite = ViteFor(folder, cancellationToken);
        if (Aliased(vite?.Aliases ?? [], clean, takeFirst: true) is { } aliased)
        {
            return aliased;
        }

        foreach (TsConfig config in TsConfigsFor(folder))
        {
            if ((Aliased(config.Paths, clean, takeFirst: false) ?? (config.BaseUrl is { } baseUrl && !clean.StartsWith('/') ? File(Join(baseUrl, clean)) : null)) is { } found)
            {
                return found;
            }
        }

        // "/src/main.tsx" and "/logo.svg": from Vite's root, then its public folder.
        return clean.StartsWith('/') && vite is not null ? File(Join(vite.Folder, clean)) ?? File(Join(vite.Folder, "public" + clean)) : null;
    }

    /// <param name="takeFirst">Vite applies the first alias that matches; TypeScript the most specific one.</param>
    private string? Aliased(IReadOnlyList<PathAlias> aliases, string specifier, bool takeFirst)
    {
        IEnumerable<PathAlias> matching = aliases.Where(a => a.Match(specifier) is not null);
        PathAlias? alias = takeFirst ? matching.FirstOrDefault() : matching.OrderByDescending(a => a.Suffix is null).ThenByDescending(a => a.Pattern.Length).FirstOrDefault();
        string? matched = alias?.Match(specifier);

        // Neither tool allows a second "*", and filling in many could take all the memory there is.
        return alias?.Targets.Where(t => t.Count(c => c == '*') <= 1).Select(t => File(Join("", t.Replace("*", matched, StringComparison.Ordinal)))).FirstOrDefault(f => f is not null);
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
        if (paths.Contains(path))
        {
            return path;
        }

        string extension = Path.GetExtension(path);
        return Extensions.Select(e => path + e)
            .Concat(Sources.GetValueOrDefault(extension, []).Select(e => path[..^extension.Length] + e))
            .FirstOrDefault(paths.Contains);
    }

    /// <summary>
    /// The nearest config above a file. One that only lists projects (as Vite's template has it) leaves the paths to
    /// them, so those of its projects that hold the folder come after it.
    /// </summary>
    private IReadOnlyList<TsConfig> TsConfigsFor(string folder) => _tsConfigsByFolder.GetOrAdd(folder, _ =>
    {
        if (Nearest(folder, TsConfigNames) is not { } path)
        {
            return [];
        }

        TsConfig config = _tsConfigs.Read(path);
        return [config, .. config.References.Where(r => Holds(RepoPath.DirectoryOf(r), folder)).Select(_tsConfigs.Read)];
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

    private static bool Holds(string outer, string folder) => outer.Length == 0 || folder == outer || folder.StartsWith(outer + "/", StringComparison.Ordinal);

    private sealed record ViteRoot(string Folder, IReadOnlyList<PathAlias> Aliases);
}
