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

    private const string ConfigDir = "${configDir}";

    private static readonly JsonDocumentOptions Lenient = new() { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    private readonly ConcurrentDictionary<string, TsConfig> _read = new(StringComparer.Ordinal);

    public TsConfig Read(string path) => _read.GetOrAdd(path, p =>
    {
        int filesLeft = MaxFiles;
        return Read(p, RepoPath.DirectoryOf(p), ref filesLeft);
    });

    /// <param name="ownFolder">The folder of the config that was asked for: what <c>${configDir}</c> means in one it extends.</param>
    private TsConfig Read(string path, string ownFolder, ref int filesLeft)
    {
        if (filesLeft-- <= 0 || !texts.TryGetValue(path, out string? text))
        {
            return TsConfig.Empty;
        }

        try
        {
            using JsonDocument json = JsonDocument.Parse(text, Lenient);
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return TsConfig.Empty;
            }

            string folder = RepoPath.DirectoryOf(path);
            TsConfig config = TsConfig.Empty;

            // Of several, a later one wins, and this file over all of them. References aren't inherited.
            foreach (string parent in Strings(root, "extends"))
            {
                if (ConfigPath(folder, parent, isReference: false) is { } parentPath)
                {
                    TsConfig inherited = Read(parentPath, ownFolder, ref filesLeft);
                    config = new TsConfig(inherited.BaseUrl ?? config.BaseUrl, inherited.Paths.Count > 0 ? inherited.Paths : config.Paths, []);
                }
            }

            if (root.TryGetProperty("compilerOptions", out JsonElement options) && options.ValueKind == JsonValueKind.Object)
            {
                string? baseUrl = Strings(options, "baseUrl").Select(b => Folder(folder, ownFolder, b)).FirstOrDefault() ?? config.BaseUrl;
                IReadOnlyList<PathAlias> paths = options.TryGetProperty("paths", out JsonElement map) && map.ValueKind == JsonValueKind.Object
                    ? [.. map.EnumerateObject().Select(p => Alias(p, baseUrl ?? folder, ownFolder)).OfType<PathAlias>()]
                    : config.Paths;
                config = new TsConfig(baseUrl, paths, []);
            }

            return config with { References = References(root, folder) };
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException)
        {
            // InvalidOperationException: a string that isn't Unicode, such as "\ud800".
            return TsConfig.Empty;
        }
    }

    private List<string> References(JsonElement root, string folder)
    {
        if (!root.TryGetProperty("references", out JsonElement references) || references.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return [.. references.EnumerateArray().Where(r => r.ValueKind == JsonValueKind.Object).SelectMany(r => Strings(r, "path"))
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

    private static PathAlias? Alias(JsonProperty entry, string folder, string ownFolder)
    {
        string[] parts = entry.Name.Split('*');
        string[] targets = entry.Value.ValueKind == JsonValueKind.Array
            ? [.. entry.Value.EnumerateArray().Where(t => t.ValueKind == JsonValueKind.String).Select(t => Folder(folder, ownFolder, t.GetString()!)).OfType<string>()]
            : [];
        return parts.Length > 2 || targets.Length == 0 ? null : new PathAlias(parts[0], parts.Length == 2 ? parts[1] : null, targets);
    }

    private static string? Folder(string folder, string ownFolder, string path) =>
        path.StartsWith(ConfigDir, StringComparison.Ordinal) ? Join(ownFolder, path[ConfigDir.Length..]) : path.StartsWith('/') ? null : Join(folder, path);

    /// <summary>A property that is a string or a list of them.</summary>
    private static List<string> Strings(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out JsonElement value))
        {
            return [];
        }

        return value.ValueKind switch
        {
            JsonValueKind.String => [value.GetString()!],
            JsonValueKind.Array => [.. value.EnumerateArray().Where(v => v.ValueKind == JsonValueKind.String).Select(v => v.GetString()!)],
            _ => [],
        };
    }
}
