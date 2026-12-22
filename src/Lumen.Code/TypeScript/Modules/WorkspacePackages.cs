using System.Text.Json;
using Lumen.Code.Symbols;
using static Lumen.Code.Slicing.Links.StyleEdges;

namespace Lumen.Code.TypeScript.Modules;

/// <summary>
/// The packages a repository holds itself (<c>packages/ui</c>, imported as <c>@acme/ui</c>), known by the name in their
/// package.json. A package usually says it starts at its build output, which isn't committed: its source stands in for it.
/// </summary>
internal sealed class WorkspacePackages
{
    /// <summary>As large as a source file may be.</summary>
    private const int MaxChars = 500_000;

    // What a bundler picks, code before types.
    private static readonly string[] Conditions = ["source", "import", "module", "browser", "development", "default", "node", "require", "types"];

    private static readonly string[] EntryFields = ["source", "module", "main", "types"];

    private static readonly string[] OutputFolders = ["dist", "build", "lib", "out", "esm", "cjs"];

    private readonly Dictionary<string, Package> _byName = new(StringComparer.Ordinal);

    /// <param name="configs">Texts by path; those called package.json are read.</param>
    public WorkspacePackages(IReadOnlyDictionary<string, string> configs)
    {
        HashSet<string> twice = new(StringComparer.Ordinal);
        foreach ((string path, string text) in configs.Where(c => IsPackage(c.Key) && c.Value.Length <= MaxChars).OrderBy(c => c.Key, StringComparer.Ordinal))
        {
            // A name two packages have says nothing about which is meant.
            if (Read(path, text) is { } package && !_byName.TryAdd(package.Name, package))
            {
                twice.Add(package.Name);
            }
        }

        foreach (string name in twice)
        {
            _byName.Remove(name);
        }
    }

    public static bool IsPackage(string path) => path == "package.json" || path.EndsWith("/package.json", StringComparison.Ordinal);

    /// <summary>The file a bare specifier means in one of the packages, or null.</summary>
    /// <param name="file">Finds a repository path as written, or with an extension or index file added.</param>
    public string? Resolve(string specifier, Func<string?, string?> file)
    {
        string[] parts = specifier.Split('/');
        int length = specifier.StartsWith('@') ? 2 : 1;
        if (parts.Length < length || !_byName.TryGetValue(string.Join('/', parts[..length]), out Package? package))
        {
            return null;
        }

        string inside = string.Join('/', parts[length..]);
        List<string> targets = [];
        if (package.Exports is { } exports)
        {
            targets.AddRange(Exported(exports, inside.Length == 0 ? "." : "./" + inside));
            if (targets.Count == 0)
            {
                return null;
            }
        }
        else
        {
            targets.AddRange(inside.Length == 0 ? package.Entries : [inside]);
        }

        foreach (string target in targets)
        {
            if (file(Join(package.Folder, target)) is { } found)
            {
                return found;
            }
        }

        // Built, and the output isn't committed: dist/orders/index.js comes from src/orders/index.ts.
        foreach (string source in targets.Select(SourceOf).OfType<string>().Concat(inside.Length == 0 ? ["src/index", "index"] : ["src/" + inside]))
        {
            if (file(Join(package.Folder, source)) is { } found)
            {
                return found;
            }
        }

        return null;
    }

    private static string? SourceOf(string target)
    {
        string[] parts = [.. target.Split('/').Where(p => p.Length > 0 && p != ".")];
        int kept = parts.TakeWhile(p => OutputFolders.Contains(p)).Count();
        if (kept == 0 || kept == parts.Length)
        {
            return null;
        }

        string path = "src/" + string.Join('/', parts[kept..]);
        return path.EndsWith(".d.ts", StringComparison.Ordinal) ? path[..^".d.ts".Length] : path;
    }

    private static List<string> Exported(JsonElement exports, string path)
    {
        bool byPath = exports.ValueKind == JsonValueKind.Object && exports.EnumerateObject().Any(p => p.Name.StartsWith('.'));
        if (!byPath)
        {
            return path == "." ? Targets(exports) : [];
        }

        if (exports.TryGetProperty(path, out JsonElement exact))
        {
            return Targets(exact);
        }

        // "./*": "./src/*.ts", the longest prefix first.
        foreach (JsonProperty pattern in exports.EnumerateObject().Where(p => p.Name.Split('*').Length == 2).OrderByDescending(p => p.Name.IndexOf('*', StringComparison.Ordinal)))
        {
            string[] ends = pattern.Name.Split('*');
            if (path.Length >= ends[0].Length + ends[1].Length && path.StartsWith(ends[0], StringComparison.Ordinal) && path.EndsWith(ends[1], StringComparison.Ordinal))
            {
                string matched = path[ends[0].Length..(path.Length - ends[1].Length)];
                return [.. Targets(pattern.Value).Where(t => t.Count(c => c == '*') <= 1).Select(t => t.Replace("*", matched, StringComparison.Ordinal))];
            }
        }

        return [];
    }

    /// <summary>The files a value leads to: a path, a list, or a path for each condition.</summary>
    private static List<string> Targets(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => [value.GetString()!],
        JsonValueKind.Array => [.. value.EnumerateArray().SelectMany(Targets)],
        JsonValueKind.Object => [.. Conditions.SelectMany(c => value.TryGetProperty(c, out JsonElement inner) ? Targets(inner) : [])],
        _ => [],
    };

    private static Package? Read(string path, string text)
    {
        try
        {
            using JsonDocument json = JsonDocument.Parse(text);
            JsonElement root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object || Text(root, "name") is not { Length: > 0 } name)
            {
                return null;
            }

            JsonElement? exports = root.TryGetProperty("exports", out JsonElement e) && e.ValueKind != JsonValueKind.Null ? e.Clone() : null;

            // Read once here, so text that isn't Unicode fails here and not when an import is looked up.
            if (exports is { } all)
            {
                _ = Targets(all).Count + (all.ValueKind == JsonValueKind.Object ? all.EnumerateObject().Sum(p => p.Name.Length + Targets(p.Value).Count) : 0);
            }

            return new Package(name, RepoPath.DirectoryOf(path), exports, [.. EntryFields.Select(f => Text(root, f)).OfType<string>()]);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            return null;
        }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private sealed record Package(string Name, string Folder, JsonElement? Exports, IReadOnlyList<string> Entries);
}
