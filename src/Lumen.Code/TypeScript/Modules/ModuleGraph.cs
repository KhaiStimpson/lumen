namespace Lumen.Code.TypeScript.Modules;

/// <summary>The modules of one commit and what they name in each other.</summary>
internal sealed class ModuleGraph(IReadOnlyDictionary<string, ModuleFile> files, ModuleResolver resolver)
{
    /// <summary>Real chains of index files are a handful long; each step here is a stack frame.</summary>
    private const int MaxDepth = 100;

    /// <summary>
    /// Where a name that <paramref name="path"/> exports is declared, through index files and other modules that only
    /// pass it on. Null when it exports no such name, or the trail leaves the repository or forks.
    /// </summary>
    public ModuleOrigin? Origin(string path, string name) => Origin(path, name, [], 0);

    private ModuleOrigin? Origin(string path, string name, HashSet<ModuleOrigin> visited, int depth)
    {
        if (depth > MaxDepth || !visited.Add(new ModuleOrigin(path, name)) || !files.TryGetValue(path, out ModuleFile? file))
        {
            return null;
        }

        if (file.Exports.FirstOrDefault(e => e.Name == name && name != "*") is { } export)
        {
            if (export.Specifier is not null)
            {
                return Follow(path, export.Specifier, export.Source!, visited, depth);
            }

            // import { a } from './a'; export { a };
            ModuleImport? import = file.Imports.FirstOrDefault(i => i.Names.Any(n => n.Local == export.Source));
            return import is null
                ? new ModuleOrigin(path, export.Source ?? name)
                : Follow(path, import.Specifier, import.Names.First(n => n.Local == export.Source).Name, visited, depth);
        }

        // "export *" passes on everything but the default. A name two of them have is nobody's.
        if (name == "default")
        {
            return null;
        }

        List<ModuleOrigin> found = [.. file.Exports.Where(e => e.Name == "*").Select(e => Follow(path, e.Specifier!, name, visited, depth)).OfType<ModuleOrigin>().Distinct().Take(2)];
        return found is [ModuleOrigin only] ? only : null;
    }

    private ModuleOrigin? Follow(string from, string specifier, string name, HashSet<ModuleOrigin> visited, int depth) =>
        resolver.Resolve(from, specifier) is not { } target ? null
        : name == "*" ? new ModuleOrigin(target, "*")
        : Origin(target, name, visited, depth + 1);
}
