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
    public ModuleOrigin? Origin(string path, string name) => Trace(path, name, [], 0).Origin;

    private Trail Trace(string path, string name, HashSet<ModuleOrigin> visited, int depth)
    {
        if (depth > MaxDepth)
        {
            return Trail.Forked;
        }

        if (!visited.Add(new ModuleOrigin(path, name)) || !files.TryGetValue(path, out ModuleFile? file))
        {
            return Trail.None;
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
                ? new Trail(new ModuleOrigin(path, export.Source ?? name))
                : Follow(path, import.Specifier, import.Names.First(n => n.Local == export.Source).Name, visited, depth);
        }

        // "export *" passes on everything but the default. A name two of them have is nobody's, here and in every module
        // that passes it on. One from a package can't be looked into, but if it had the name too, no import of it would compile.
        if (name == "default")
        {
            return Trail.None;
        }

        Trail found = Trail.None;
        foreach (ModuleExport star in file.Exports.Where(e => e.Name == "*"))
        {
            Trail next = Follow(path, star.Specifier!, name, visited, depth);
            if (next.IsForked || (found.Origin is not null && next.Origin is not null && found.Origin != next.Origin))
            {
                return Trail.Forked;
            }

            found = next.Origin is null ? found : next;
        }

        return found;
    }

    private Trail Follow(string from, string specifier, string name, HashSet<ModuleOrigin> visited, int depth) =>
        resolver.Resolve(from, specifier) is not { } target ? Trail.None
        : name == "*" ? new Trail(new ModuleOrigin(target, "*"))
        : Trace(target, name, visited, depth + 1);

    /// <param name="IsForked">More than one declaration may be meant, which is not the same as there being none.</param>
    private readonly record struct Trail(ModuleOrigin? Origin, bool IsForked = false)
    {
        public static Trail None { get; }

        public static Trail Forked { get; } = new(null, IsForked: true);
    }
}
