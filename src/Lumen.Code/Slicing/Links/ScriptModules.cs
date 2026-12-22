using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.Slicing.Links;

/// <summary>What the TypeScript files of a commit mean by the names they use, and which of them are pages.</summary>
internal sealed class ScriptModules
{
    /// <summary>Instances of classes and modules inside modules that are followed for one name.</summary>
    private const int MaxHops = 5;

    private readonly IReadOnlyDictionary<string, TypeScriptFile> _files;
    private readonly ModuleResolver _resolver;
    private readonly ModuleGraph _graph;
    private readonly Dictionary<string, Dictionary<string, (string Specifier, string Name)>> _imports = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ScriptPage> _pages = new(StringComparer.Ordinal);

    public ScriptModules(IReadOnlyDictionary<string, TypeScriptFile> files, IReadOnlyDictionary<string, string> configs, IReadOnlySet<string> paths)
    {
        _files = files;
        _resolver = new ModuleResolver(paths, configs);
        _graph = new ModuleGraph(files.ToDictionary(f => f.Key, f => f.Value.Module, StringComparer.Ordinal), _resolver);
        foreach (TypeScriptFile file in files.Values)
        {
            Dictionary<string, (string, string)> names = new(StringComparer.Ordinal);
            foreach (ModuleImport import in file.Module.Imports)
            {
                foreach (ImportedName name in import.Names)
                {
                    names.TryAdd(name.Local, (import.Specifier, name.Name));
                }
            }

            _imports[file.Path] = names;
        }

        FindPages();
    }

    /// <summary>Pages by the file that holds them.</summary>
    public IReadOnlyDictionary<string, ScriptPage> Pages => _pages;

    /// <summary>Files that map routes to pages: every page's, so no one page's.</summary>
    public HashSet<string> Routers { get; } = new(StringComparer.Ordinal);

    public string? Resolve(string from, string specifier) => _resolver.Resolve(from, specifier);

    /// <summary>The package a name is imported from, when it isn't a file of the commit.</summary>
    public string? PackageOf(string path, string name) =>
        _imports[path].TryGetValue(name, out (string Specifier, string Name) import) && Resolve(path, import.Specifier) is null ? import.Specifier : null;

    /// <summary>What a name used in a file stands for ("orderApi.list"), or null when that isn't in the commit.</summary>
    public ScriptTarget? Target(string path, string reference) => Target(path, reference.Split('.'), 0);

    private ScriptTarget? Target(string path, string[] parts, int hops)
    {
        if (!_files.TryGetValue(path, out TypeScriptFile? file) || hops > MaxHops)
        {
            return null;
        }

        if (_imports[path].TryGetValue(parts[0], out (string Specifier, string Name) import))
        {
            return Resolve(path, import.Specifier) is { } target ? Exported(target, import.Name, parts[1..], hops) : null;
        }

        return file.Find(parts[0]) is null ? null : Member(file, parts, hops);
    }

    private ScriptTarget? Exported(string path, string name, string[] members, int hops)
    {
        if (hops > MaxHops)
        {
            return null;
        }

        if (!_files.ContainsKey(path))
        {
            return new ScriptTarget(path, null);
        }

        if (name == "*")
        {
            return members.Length == 0 ? new ScriptTarget(path, "*") : Exported(path, members[0], members[1..], hops + 1);
        }

        if (_graph.Origin(path, name) is not { } origin)
        {
            return new ScriptTarget(path, null);
        }

        ScriptTarget? target = origin.Name == "*" ? Exported(origin.Path, "*", members, hops + 1)
            : _files.TryGetValue(origin.Path, out TypeScriptFile? file) ? Member(file, [origin.Name, .. members], hops + 1)
            : new ScriptTarget(origin.Path, null);
        return target is { } found && found.Path != path ? found with { Through = path } : target;
    }

    /// <summary>The longest of the dotted names that is a declaration.</summary>
    private ScriptTarget? Member(TypeScriptFile file, string[] parts, int hops)
    {
        if (parts.Length > 1 && file.Find(parts[0])?.InstanceOf is { } type && Target(file.Path, [type, .. parts[1..]], hops + 1) is { } inherited)
        {
            return inherited;
        }

        for (int length = parts.Length; length > 0; length--)
        {
            string name = string.Join('.', parts[..length]);
            if (file.Find(name) is not null)
            {
                return new ScriptTarget(file.Path, name);
            }
        }

        return new ScriptTarget(file.Path, null);
    }

    public ScriptDeclaration? Declaration(ScriptTarget target) => target.Name is { } name && _files.TryGetValue(target.Path, out TypeScriptFile? file) ? file.Find(name) : null;

    private void FindPages()
    {
        List<(TypeScriptFile Router, ScriptRoute Route, List<(string Path, string Component)> Shown)> routes = [];
        foreach (TypeScriptFile file in _files.Values.Where(f => f.Routes.Count > 0))
        {
            Routers.Add(file.Path);
            foreach (ScriptRoute route in file.Routes)
            {
                List<(string Path, string Component)> shown = [.. route.Components.Select(c => (Path: ComponentFile(file, c), c)).Where(c => c.Path is not null).Select(c => (c.Path!, c.c))];
                if (route.Module is { } module && Resolve(file.Path, module) is { } loaded)
                {
                    shown.Add((loaded, Path.GetFileNameWithoutExtension(loaded)));
                }

                routes.Add((file, route, shown));
            }
        }

        // A header or toolbar beside the page is in every route's element; the page is what only this one has.
        Dictionary<string, int> uses = routes.SelectMany(r => r.Shown.Select(s => s.Path).Distinct(StringComparer.Ordinal)).GroupBy(p => p, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        foreach ((TypeScriptFile router, ScriptRoute route, List<(string Path, string Component)> shown) in routes)
        {
            List<(string Path, string Component)> own = shown.Count > 1 && shown.Any(s => uses[s.Path] == 1) ? [.. shown.Where(s => uses[s.Path] == 1)] : shown;
            foreach ((string path, string component) in own.Where(s => _files.ContainsKey(s.Path) && !Routers.Contains(s.Path)))
            {
                if (!_pages.TryGetValue(path, out ScriptPage? page))
                {
                    _pages[path] = page = new ScriptPage(component.Split('.')[^1]);
                }

                page.Routes.Add((router.Path, route));
                page.Lines.UnionWith(LinesOf(router, route, component).Select(l => (router.Path, l)));
            }
        }
    }

    /// <summary>The file a route's component is in; <c>const OrdersPage = lazy(() => import('./OrdersPage'))</c> is followed to its module.</summary>
    private string? ComponentFile(TypeScriptFile router, string component)
    {
        if (Target(router.Path, component) is not { } target)
        {
            return null;
        }

        return Declaration(target) is { LoadedModules: [var module] } ? Resolve(target.Path, module) : target.Path;
    }

    /// <summary>The lines of a router that are about one page: its route, and where its component is imported or loaded.</summary>
    private IEnumerable<int> LinesOf(TypeScriptFile router, ScriptRoute route, string component)
    {
        string name = component.Split('.')[0];
        IEnumerable<int> lines = Enumerable.Range(route.StartLine, route.EndLine - route.StartLine + 1);
        if (_imports[router.Path].TryGetValue(name, out (string Specifier, string Name) import))
        {
            // import { OrdersPage, OrderPage } from './pages' is about both.
            lines = _imports[router.Path].Values.Count(i => i.Specifier == import.Specifier) > 1 ? lines : lines.Append(router.ImportLines[import.Specifier]);
        }
        else if (router.Find(name) is { LoadedModules.Count: 1 } loaded)
        {
            lines = lines.Concat(Enumerable.Range(loaded.StartLine, loaded.EndLine - loaded.StartLine + 1));
        }

        return lines;
    }
}

/// <param name="Name">The declaration; "*" for the whole module, null when only the file is known.</param>
internal readonly record struct ScriptTarget(string Path, string? Name)
{
    /// <summary>The index file that passes the name on, when it isn't imported from where it is declared.</summary>
    public string? Through { get; init; }
}

/// <summary>A component a route shows.</summary>
internal sealed record ScriptPage(string Title)
{
    public List<(string Router, ScriptRoute Route)> Routes { get; } = [];

    /// <summary>The lines of routers that are about this page alone.</summary>
    public HashSet<(string Router, int Line)> Lines { get; } = [];
}
