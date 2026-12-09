using System.Text.RegularExpressions;
using static Lumen.Roslyn.Slicing.Links.CSharpEdges;
using static Lumen.Roslyn.Slicing.Links.StyleEdges;

namespace Lumen.Roslyn.Slicing.Links;

/// <summary>
/// Name resolution without a compiler: a simple name resolves to the one declared type the file can see, by its own
/// namespace, its usings (global ones included), and its namespace's parents. Two candidates left means unresolved.
/// </summary>
internal sealed class Names(RepositoryIndex index)
{
    private readonly Dictionary<(string, string, bool), TypeInfo?> _cache = [];
    private readonly Dictionary<string, HashSet<string>> _visible = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<TypeInfo>> _implementations = new(StringComparer.Ordinal);
    private ILookup<string, TypeInfo>? _byBaseName;
    private readonly Dictionary<string, (string, List<string>)> _razorScopes = new(StringComparer.Ordinal);
    private Dictionary<string, List<TypeInfo>>? _bySuffix;

    /// <summary>
    /// Types whose qualified name is <paramref name="name"/> or ends with "." + <paramref name="name"/>, in index
    /// order. Every dotted suffix is indexed once; scanning each simple name's candidates per view was quadratic
    /// when every page's model is called IndexModel.
    /// </summary>
    public List<TypeInfo> QualifiedSuffix(string name)
    {
        if (_bySuffix is null)
        {
            Dictionary<string, List<TypeInfo>> map = new(StringComparer.Ordinal);
            foreach (TypeInfo type in Index.Types)
            {
                string qualified = type.QualifiedName;
                for (int at = 0; at >= 0; at = qualified.IndexOf('.', at) is var dot and >= 0 ? dot + 1 : -1)
                {
                    string suffix = qualified[at..];
                    if (!map.TryGetValue(suffix, out List<TypeInfo>? list))
                    {
                        map[suffix] = list = [];
                    }

                    if (list.Count == 0 || !ReferenceEquals(list[^1], type))
                    {
                        list.Add(type);
                    }
                }
            }

            _bySuffix = map;
        }

        return _bySuffix.GetValueOrDefault(name) ?? [];
    }

    public RepositoryIndex Index { get; } = index;

    /// <summary>
    /// One entry per type: a partial class declared across several files is one type, not several candidates that
    /// make its name ambiguous. The part in the file named after the type stands for it, else the first.
    /// </summary>
    private static IReadOnlyList<TypeInfo> Whole(IReadOnlyList<TypeInfo> declarations)
    {
        if (declarations.Count <= 1 || declarations.Select(d => d.QualifiedName).Distinct(StringComparer.Ordinal).Count() == declarations.Count)
        {
            return declarations;
        }

        return [.. declarations.GroupBy(d => d.QualifiedName, StringComparer.Ordinal)
            .Select(g => g.FirstOrDefault(d => Path.GetFileName(d.Path).Split('.')[0] == d.SimpleName) ?? g.First())];
    }

    /// <summary>Every file that declares part of this type: the one resolved to, then the others.</summary>
    public IEnumerable<TypeInfo> Parts(TypeInfo type)
    {
        yield return type;
        foreach (TypeInfo other in Index.Named(type.SimpleName))
        {
            if (other.QualifiedName == type.QualifiedName && other.Path != type.Path)
            {
                yield return other;
            }
        }
    }

    public TypeInfo? Resolve(TypeRef reference, CSharpFile file)
    {
        if (reference.Qualifier is { } qualifier)
        {
            string full = $"{qualifier}.{reference.Name}";
            return Index.Named(reference.Name).FirstOrDefault(t => t.QualifiedName == full || t.QualifiedName.EndsWith("." + full, StringComparison.Ordinal) || t.Name == full);
        }

        return ResolveSimple(reference.Name, file);
    }

    /// <summary>
    /// Classes and records implementing <paramref name="contract"/>. Indexed by base-type name once, then cached per
    /// contract: scanning every type for each injected interface was quadratic on a large repository.
    /// </summary>
    public List<TypeInfo> Implementations(TypeInfo contract)
    {
        if (_implementations.TryGetValue(contract.QualifiedName, out List<TypeInfo>? known))
        {
            return known;
        }

        _byBaseName ??= Index.Types.Where(t => !t.IsInterface && t.Kind is "class" or "record")
            .SelectMany(t => t.BaseTypes.Select(b => (b.Name, Type: t)))
            .ToLookup(x => x.Name, x => x.Type, StringComparer.Ordinal);
        List<TypeInfo> found = _byBaseName[contract.SimpleName].Distinct()
            .Where(t => t.BaseTypes.Any(b => b.Name == contract.SimpleName && Resolve(b, Index.CSharp[t.Path]) is { } resolved && resolved.QualifiedName == contract.QualifiedName))
            .DistinctBy(t => t.QualifiedName)
            .ToList();
        _implementations[contract.QualifiedName] = found;
        return found;
    }

    /// <summary>A type written where only a type can stand (a constructor parameter, a base type, a DbSet's entity).</summary>
    public TypeInfo? ResolveSimple(string name, CSharpFile file) => ResolveSimple(name, file, null);

    /// <summary>
    /// With <paramref name="written"/> (the names used around it), the name is any identifier in a body, so it only
    /// resolves to a type the file can see: `Activity.Current` is not the repository's `Activity` entity unless its
    /// namespace is the file's own, imported, or written out before it.
    /// </summary>
    public TypeInfo? ResolveSimple(string name, CSharpFile file, IReadOnlySet<string>? written)
    {
        bool strict = written is not null;
        if (_cache.TryGetValue((file.Path, name, strict), out TypeInfo? cached))
        {
            return cached;
        }

        IReadOnlyList<TypeInfo> candidates = Whole(Index.Named(name));
        TypeInfo? resolved = Pick(candidates, file.Path, file.Namespace, file.Usings.Concat(Index.GlobalUsings));
        if (resolved is not null && strict && candidates.Count == 1 && !Sees(file, resolved, written!))
        {
            resolved = null;
        }

        // The qualifier check reads the names around it, which differ per member: only what doesn't depend on them is cached.
        if (resolved is not null || candidates.Count != 1)
        {
            _cache[(file.Path, name, strict)] = resolved;
        }

        return resolved;
    }

    private bool Sees(CSharpFile file, TypeInfo type, IReadOnlySet<string> written)
    {
        if (type.Path == file.Path || type.Namespace.Length == 0)
        {
            return true;
        }

        if (!_visible.TryGetValue(file.Path, out HashSet<string>? visible))
        {
            visible = file.Usings.Concat(Index.GlobalUsings).ToHashSet(StringComparer.Ordinal);
            for (string parent = file.Namespace; parent.Length > 0; parent = parent.Contains('.', StringComparison.Ordinal) ? parent[..parent.LastIndexOf('.')] : "")
            {
                visible.Add(parent);
            }

            _visible[file.Path] = visible;
        }

        if (visible.Contains(type.Namespace))
        {
            return true;
        }

        // Partly qualified: `Models.Order` from namespace `Shop.Web` names `Shop.Web.Models.Order`, and a fully
        // written-out `Shop.Web.Models.Order` names it from anywhere.
        string[] segments = type.Namespace.Split('.');
        for (int keep = segments.Length - 1; keep >= 0; keep--)
        {
            string prefix = string.Join('.', segments[..keep]);
            if ((keep == 0 || visible.Contains(prefix)) && segments[keep..].All(written.Contains))
            {
                return true;
            }
        }

        return false;
    }

    public TypeInfo? ResolveRazorModel(string name, RazorFile view)
    {
        string clean = name.Split('<')[0].Trim();
        if (clean.Contains('.', StringComparison.Ordinal))
        {
            string simple = clean[(clean.LastIndexOf('.') + 1)..];
            List<TypeInfo> exact = OneTypeEach(QualifiedSuffix(clean));
            if (exact.Count == 1)
            {
                return exact[0];
            }

            clean = simple;
        }

        (string ns, List<string> usings) = RazorScope(view);
        return Pick(OneTypeEach(Index.Named(clean)), view.Path, ns, usings);
    }

    /// <summary>
    /// The types a view's <c>@model</c> names: the type itself, or what a wrapper holds
    /// (<c>IReadOnlyList&lt;OrderLine&gt;</c> → <c>OrderLine</c>); each resolved as
    /// <see cref="ResolveRazorModel"/> does.
    /// </summary>
    public List<TypeInfo> ResolveRazorModelTypes(string name, RazorFile view)
    {
        if (ResolveRazorModel(name, view) is { } whole)
        {
            return [whole];
        }

        return [.. Regex.Matches(name, @"[A-Za-z_][\w\.]*").Skip(1).Select(m => ResolveRazorModel(m.Value, view)).OfType<TypeInfo>().DistinctBy(t => t.QualifiedName)];
    }

    /// <summary>
    /// The namespace Razor compiles a view into and the usings it sees: the nearest <c>@namespace</c> (its own, else
    /// a <c>_ViewImports</c>'s) plus the folders between that file and the view, as Razor does
    /// ("Shop.Web.Pages" + Pages/Orders/Details.cshtml → "Shop.Web.Pages.Orders"), and every
    /// <c>_ViewImports</c> up the folder chain's usings. Cached per view.
    /// </summary>
    public (string Namespace, List<string> Usings) RazorScope(RazorFile view)
    {
        if (_razorScopes.TryGetValue(view.Path, out (string, List<string>) known))
        {
            return known;
        }

        List<string> usings = new(view.Usings);
        string? ns = view.Namespace;
        List<string> imports = Lookups.For(Index).AppliesTo(view.Path, "_ViewImports.cshtml");
        for (int i = imports.Count - 1; i >= 0; i--)
        {
            if (!Index.Razor.TryGetValue(imports[i], out RazorFile? file))
            {
                continue;
            }

            usings.AddRange(file.Usings);
            if (ns is null && file.Namespace is { } declared)
            {
                string from = Path.GetDirectoryName(file.Path)?.Replace('\\', '/') ?? "";
                string to = Path.GetDirectoryName(view.Path)?.Replace('\\', '/') ?? "";
                string rest = to.Length > from.Length ? to[(from.Length == 0 ? 0 : from.Length + 1)..] : "";
                ns = rest.Length == 0 ? declared : declared + "." + rest.Replace('/', '.');
            }
        }

        return _razorScopes[view.Path] = (ns ?? "", usings);
    }

    /// <summary>
    /// A partial class declared in two files is one type: keep the declaration in a page's own code-behind
    /// (Detail.cshtml.cs, not Detail.Compose.cshtml.cs), else the first.
    /// </summary>
    private List<TypeInfo> OneTypeEach(IReadOnlyList<TypeInfo> candidates) =>
        candidates.Count <= 1
            ? [.. candidates]
            : [.. candidates.GroupBy(c => c.QualifiedName, StringComparer.Ordinal)
                .Select(g => g.FirstOrDefault(c => c.Path.EndsWith(".cshtml.cs", StringComparison.Ordinal) && Index.Razor.ContainsKey(c.Path[..^3])) ?? g.First())];

    private static TypeInfo? Pick(IReadOnlyList<TypeInfo> candidates, string path, string ns, IEnumerable<string> usings)
    {
        if (candidates.Count <= 1)
        {
            return candidates.Count == 1 ? candidates[0] : null;
        }

        // The file's own type, then its namespace, then what it imports, then the namespace's parents.
        List<TypeInfo> sameFile = candidates.Where(c => c.Path == path).ToList();
        if (sameFile.Count == 1)
        {
            return sameFile[0];
        }

        List<TypeInfo> sameNamespace = candidates.Where(c => c.Namespace == ns).ToList();
        if (sameNamespace.Count == 1)
        {
            return sameNamespace[0];
        }

        HashSet<string> visible = usings.ToHashSet(StringComparer.Ordinal);
        for (string parent = ns; parent.Length > 0; parent = parent.Contains('.', StringComparison.Ordinal) ? parent[..parent.LastIndexOf('.')] : "")
        {
            visible.Add(parent);
        }

        List<TypeInfo> imported = candidates.Where(c => visible.Contains(c.Namespace)).ToList();
        return imported.Count == 1 ? imported[0] : null;
    }
}
