using System.Collections.Concurrent;
using System.Text.Json;
using Lumen.Code.Symbols;
using static Lumen.Code.Slicing.Links.StyleEdges;

namespace Lumen.Code.TypeScript.Modules;

/// <summary>
/// Reads tsconfig.json and jsconfig.json files as text, following <c>extends</c> within the repository. A config shipped
/// in an npm package isn't there to read, and says nothing.
/// </summary>
internal sealed class TsConfigReader(IReadOnlyDictionary<string, string> texts)
{
    /// <summary>
    /// Files read for one config. Real chains are two or three long; without a total, configs that each extend the next
    /// one twice take twice as long with every step.
    /// </summary>
    private const int MaxFiles = 20;

    /// <summary>Projects one config lists that are looked at.</summary>
    private const int MaxReferences = 200;

    /// <summary>Files and folders of one project that are looked at.</summary>
    private const int MaxRoots = 200;

    /// <summary>As large as a source file may be.</summary>
    private const int MaxChars = 500_000;

    private const string ConfigDir = "${configDir}";

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly ConcurrentDictionary<string, TsConfig> _read = new(StringComparer.Ordinal);

    public TsConfig Read(string path) => _read.GetOrAdd(path, p =>
    {
        int filesLeft = MaxFiles;
        string folder = RepoPath.DirectoryOf(p);
        Options options = Read(p, folder, ref filesLeft);

        // Paths start at the base URL, whichever config set it; without one, at the config that lists them.
        string start = options.BaseUrl ?? options.PathsFolder;
        return new TsConfig(
            options.BaseUrl,
            [.. options.Paths.Select(a => Alias(a.Key, a.Value, start, folder)).OfType<PathAlias>()],
            options.Files is null && options.Include is null ? [folder] : [.. (options.Files ?? []).Concat(options.Include ?? []).Take(MaxRoots)],
            options.References);
    });

    /// <param name="ownFolder">The folder of the config that was asked for: what <c>${configDir}</c> means in one it extends.</param>
    private Options Read(string path, string ownFolder, ref int filesLeft)
    {
        if (filesLeft-- <= 0 || !texts.TryGetValue(path, out string? text) || text.Length > MaxChars)
        {
            return Options.None;
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(text, Lenient);
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Options.None;
            }

            string folder = RepoPath.DirectoryOf(path);
            Options options = Options.None;

            // Of several, a later one wins, and this file over all of them. References aren't inherited.
            foreach (string parent in Text(root, "extends") is { } one ? [one] : List(root, "extends") ?? [])
            {
                if (ConfigPath(folder, parent, isReference: false) is { } parentPath)
                {
                    options = options.Under(Read(parentPath, ownFolder, ref filesLeft));
                }
            }

            JsonElement compiler = root.TryGetProperty("compilerOptions", out JsonElement c) && c.ValueKind == JsonValueKind.Object ? c : default;
            bool hasPaths = compiler.ValueKind == JsonValueKind.Object && compiler.TryGetProperty("paths", out JsonElement map) && map.ValueKind == JsonValueKind.Object;
            return options.Under(new Options(
                compiler.ValueKind == JsonValueKind.Object && Text(compiler, "baseUrl") is { } baseUrl ? Folder(folder, ownFolder, baseUrl) : null,
                hasPaths ? [.. compiler.GetProperty("paths").EnumerateObject().Select(p => KeyValuePair.Create(p.Name, Strings(p.Value)))] : null,
                folder,
                Roots(List(root, "files"), folder, ownFolder),
                Roots(List(root, "include"), folder, ownFolder),
                References(root, folder)));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that isn't Unicode, such as "\ud800".
            return Options.None;
        }
    }

    /// <summary>The part of each pattern before its first wildcard: <c>src/**/*.tsx</c> covers what is in <c>src</c>.</summary>
    private static string[]? Roots(List<string>? patterns, string folder, string ownFolder) =>
        patterns is null ? null : [.. patterns.Select(p => Folder(folder, ownFolder, string.Join('/', p.Split('/').TakeWhile(s => !s.Contains('*') && !s.Contains('?'))))).OfType<string>()];

    private string[] References(JsonElement root, string folder)
    {
        if (!root.TryGetProperty("references", out JsonElement references) || references.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. references.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).Select(r => Text(r, "path")).OfType<string>()
            .Take(MaxReferences).Select(p => ConfigPath(folder, p, isReference: true)).OfType<string>().Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The config a relative path names: the file, the file without its extension or, in a reference, the folder it is in.</summary>
    private string? ConfigPath(string folder, string path, bool isReference)
    {
        if ((!isReference && !path.StartsWith('.')) || Join(folder, path) is not { } joined)
        {
            return null;
        }

        string inFolder = joined.Length == 0 ? "tsconfig.json" : joined + "/tsconfig.json";
        return new[] { joined, joined + ".json", inFolder }.FirstOrDefault(texts.ContainsKey);
    }

    private static PathAlias? Alias(string pattern, List<string> targets, string folder, string ownFolder)
    {
        string[] parts = pattern.Split('*');
        string[] paths = [.. targets.Select(t => Folder(folder, ownFolder, t)).OfType<string>()];
        return parts.Length > 2 || paths.Length == 0 ? null : new PathAlias(parts[0], parts.Length == 2 ? parts[1] : null, paths);
    }

    private static string? Folder(string folder, string ownFolder, string path) =>
        path.StartsWith(ConfigDir, StringComparison.Ordinal) ? Join(ownFolder, path[ConfigDir.Length..]) : path.StartsWith('/') ? null : Join(folder, path);

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<string>? List(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.Array ? Strings(value) : null;

    private static List<string> Strings(JsonElement list) =>
        list.ValueKind == JsonValueKind.Array ? [.. list.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)] : [];

    /// <summary>What one file sets; null for what it leaves to those it extends.</summary>
    private sealed record Options(string? BaseUrl, KeyValuePair<string, List<string>>[]? OwnPaths, string PathsFolder, string[]? Files, string[]? Include, string[] References)
    {
        public static Options None { get; } = new(null, null, "", null, null, []);

        public KeyValuePair<string, List<string>>[] Paths => OwnPaths ?? [];

        /// <summary>These options with those of <paramref name="over"/> on top. An empty map of paths is one that was set.</summary>
        public Options Under(Options over) => new(
            over.BaseUrl ?? BaseUrl,
            over.OwnPaths ?? OwnPaths,
            over.OwnPaths is null ? PathsFolder : over.PathsFolder,
            over.Files ?? Files,
            over.Include ?? Include,
            over.References);
    }
}
