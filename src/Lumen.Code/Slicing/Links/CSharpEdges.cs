using Lumen.Domain;
using static Lumen.Code.Slicing.LinkResolver;
using static Lumen.Code.Slicing.Links.ScriptResolution;
using static Lumen.Code.Slicing.Links.ViewResolution;

namespace Lumen.Code.Slicing.Links;

internal static class CSharpEdges
{
    private static readonly HashSet<string> Wrappers = new(StringComparer.Ordinal)
    {
        "IEnumerable", "IList", "ICollection", "IReadOnlyList", "IReadOnlyCollection", "List", "Func", "Lazy", "IOptions", "IOptionsSnapshot", "IOptionsMonitor",
    };

    internal static void CSharpLinks(RepositoryIndex index, Names names, CSharpFile file, List<PageRoute> pages, List<Link> links)
    {
        bool isTest = TestPaths.IsTest(file.Path);

        // An integration test that requests a page tests that page: `client.GetAsync("/Orders/Edit/5")`.
        if (isTest)
        {
            foreach (PageRoute page in file.RequestPaths.Select(r => RequestedPage(pages, r)).OfType<PageRoute>().DistinctBy(r => r.View))
            {
                string title = PageTitle(page.View);
                links.Add(new Link(file.Path, page.View, EdgeKind.Tests, $"`{Path.GetFileNameWithoutExtension(file.Path)}` tests page `{title}` (requests it)"));
            }
        }

        foreach (TypeInfo type in file.Types)
        {
            string from = file.Path;
            HashSet<string> injected = new(StringComparer.Ordinal);
            foreach (TypeRef parameter in type.Injected.Concat(type.Members.SelectMany(m => m.FromServices)))
            {
                Inject(names, file, type, parameter, links, injected, viaFromServices: type.Members.Any(m => m.FromServices.Contains(parameter)));
            }

            // Interfaces it implements: the implementation reaches its contract.
            foreach (TypeRef baseType in type.BaseTypes)
            {
                if (names.Resolve(baseType, file) is { IsInterface: true } contract && contract.Path != from)
                {
                    links.Add(new Link(from, contract.Path, EdgeKind.Implements, $"`{type.SimpleName}` implements `{contract.SimpleName}`"));
                }
            }

            // DbSet use: `_db.Orders` → Order. The DbContext itself is a dead end for growth (it lists every entity).
            foreach (TypeInfo context in type.Names.Select(n => names.ResolveSimple(n, file, type.Names)).OfType<TypeInfo>().Where(IsDbContext).Distinct())
            {
                if (context.Path != from)
                {
                    links.Add(new Link(from, context.Path, EdgeKind.References, $"`{type.SimpleName}` uses `{context.SimpleName}`"));
                }

                foreach ((string property, string entity) in context.DbSets.Where(kv => type.Accessed.Contains(kv.Key)))
                {
                    if (names.ResolveSimple(entity, index.CSharp[context.Path]) is { } entityType && entityType.Path != from)
                    {
                        links.Add(new Link(from, entityType.Path, EdgeKind.DbSet, $"`{type.SimpleName}` uses `{context.SimpleName}.{property}` → `{entityType.SimpleName}`"));
                    }
                }
            }

            // Everything else it names: entities, DTOs, input models, helpers. Tests "test" what they construct.
            // A DbContext names every entity, so nothing grows out of it (it is reached, never expanded).
            IReadOnlySet<string> constructed = type.Constructed;
            foreach (string name in IsDbContext(type) ? (IEnumerable<string>)[] : type.Names)
            {
                if (injected.Contains(name) || names.ResolveSimple(name, file, type.Names) is not { } target || target.Path == from || IsDbContext(target))
                {
                    continue;
                }

                // A partial class is every file that declares part of it.
                foreach (TypeInfo part in names.Parts(target).Where(p => p.Path != from))
                {
                    if (isTest && !TestPaths.IsTest(part.Path))
                    {
                        string kind = constructed.Contains(name) ? "constructs" : "uses";
                        links.Add(new Link(from, part.Path, EdgeKind.Tests, $"`{type.SimpleName}` tests `{target.SimpleName}` ({kind} it)"));
                    }
                    else
                    {
                        links.Add(new Link(from, part.Path, EdgeKind.References, $"`{type.SimpleName}` uses `{target.SimpleName}`"));
                    }
                }
            }

            // Member nodes: a handler or controller action links to what its body names, and to the services it calls
            // through the type's fields (`_orders.Save()` → `IOrderService` → `OrderService`). For sub-sections and AJAX targets.
            foreach (MemberInfo member in type.Members.Where(m => IsEntryMember(type, m)))
            {
                string node = $"{from}::{type.SimpleName}.{member.Name}";
                string what = IsHandler(member.Name) ? "a handler" : "an action";
                links.Add(new Link(node, from, EdgeKind.References, $"`{member.Name}` is {what} of `{type.SimpleName}`"));
                foreach (string name in member.Names)
                {
                    if (type.MemberTypes.TryGetValue(name, out TypeRef? declared))
                    {
                        foreach (TypeInfo service in Services(names, file, declared))
                        {
                            if (service.Path != from && !IsDbContext(service))
                            {
                                links.Add(new Link(node, service.Path, EdgeKind.References, $"`{member.Name}` calls `{service.SimpleName}` (through `{name}`)"));
                            }
                        }

                        continue;
                    }

                    if (names.ResolveSimple(name, file, member.Names) is { } target && target.Path != from && !IsDbContext(target))
                    {
                        links.Add(new Link(node, target.Path, EdgeKind.References, $"`{member.Name}` uses `{target.SimpleName}`"));
                    }
                }

                // What it reads from the database: `_db.Orders` in the handler → `Order`.
                foreach (TypeInfo context in type.MemberTypes.Where(kv => member.Names.Contains(kv.Key)).Select(kv => names.Resolve(kv.Value, file)).OfType<TypeInfo>().Where(IsDbContext).Distinct())
                {
                    foreach ((string property, string entity) in context.DbSets.Where(kv => member.Accessed.Contains(kv.Key)))
                    {
                        if (names.ResolveSimple(entity, index.CSharp[context.Path]) is { } entityType && entityType.Path != from)
                        {
                            links.Add(new Link(node, entityType.Path, EdgeKind.DbSet, $"`{member.Name}` uses `{context.SimpleName}.{property}` → `{entityType.SimpleName}`"));
                        }
                    }
                }
            }
        }

        // A tag helper (or any C#) that writes a script tag loads that script.
        foreach (string literal in file.PathLiterals)
        {
            foreach (string src in ScriptPaths(literal))
            {
                if (ResolveScript(index, file.Path, src) is { } script)
                {
                    links.Add(new Link(file.Path, script, EdgeKind.Script, $"`{Path.GetFileName(file.Path)}` writes a script tag for `{Path.GetFileName(script)}`"));
                }
            }
        }
    }

    /// <summary>What each minimal API uses, so a page that calls one isn't tied to everything in the file that maps it.</summary>
    internal static void EndpointLinks(RepositoryIndex index, Names names, List<Link> links)
    {
        // Only a request from TypeScript leads to one endpoint; a C# change is read a file at a time.
        foreach (CSharpFile file in index.TypeScript.Count == 0 ? [] : index.CSharp.Values.Where(f => f.Endpoints.Count > 0))
        {
            foreach (MappedEndpoint endpoint in file.Endpoints)
            {
                string node = ApiEndpoints.NodeOf(file, endpoint);
                string label = node[(node.IndexOf("::", StringComparison.Ordinal) + 2)..];

                // A handler that is a method of the type it is mapped in is read as if it were written there.
                List<MemberInfo> handlers = [.. file.Types.Where(t => t.SimpleName == endpoint.Type).SelectMany(t => t.Members).Where(m => m.Kind == "method" && endpoint.Names.Contains(m.Name))];
                HashSet<string> used = [.. endpoint.Names, .. handlers.SelectMany(h => h.Names)];
                HashSet<string> accessed = [.. endpoint.Accessed, .. handlers.SelectMany(h => h.Accessed)];
                foreach (TypeInfo target in used.Select(n => names.ResolveSimple(n, file, used)).OfType<TypeInfo>().Distinct())
                {
                    if (IsDbContext(target))
                    {
                        foreach ((string property, string entity) in target.DbSets.Where(s => accessed.Contains(s.Key)))
                        {
                            if (names.ResolveSimple(entity, index.CSharp[target.Path]) is { } entityType && entityType.Path != file.Path)
                            {
                                links.Add(new Link(node, entityType.Path, EdgeKind.DbSet, $"`{label}` uses `{target.SimpleName}.{property}` → `{entityType.SimpleName}`"));
                            }
                        }

                        continue;
                    }

                    IEnumerable<TypeInfo> reached = target.IsInterface && Implementations(names, target) is [var only] ? [target, only] : [target];
                    links.AddRange(reached.Where(t => t.Path != file.Path).Select(t => new Link(node, t.Path, EdgeKind.References, $"`{label}` uses `{t.SimpleName}`")));
                }
            }
        }
    }

    internal static void Inject(Names names, CSharpFile file, TypeInfo type, TypeRef parameter, List<Link> links, HashSet<string> injected, bool viaFromServices)
    {
        string verb = viaFromServices ? "takes [FromServices]" : "injects";
        if (Wrappers.Contains(parameter.Name) && parameter.Arguments.Count > 0)
        {
            // IEnumerable<T> and friends: whatever is registered, so a possible link.
            foreach (TypeRef argument in parameter.Arguments)
            {
                injected.Add(argument.Name);
                if (names.Resolve(argument, file) is { } inner)
                {
                    foreach (TypeInfo candidate in Implementations(names, inner).DefaultIfEmpty(inner))
                    {
                        links.Add(new Link(file.Path, candidate.Path, EdgeKind.Possible, $"`{type.SimpleName}` {verb} `{parameter}`: `{candidate.SimpleName}` may be one of them"));
                    }
                }
            }

            return;
        }

        injected.Add(parameter.Name);
        if (names.Resolve(parameter, file) is not { } target || target.Path == file.Path)
        {
            return;
        }

        if (!target.IsInterface)
        {
            foreach (TypeInfo part in names.Parts(target).Where(p => p.Path != file.Path))
            {
                links.Add(new Link(file.Path, part.Path, EdgeKind.Injects, $"`{type.SimpleName}` {verb} `{target.SimpleName}`"));
            }

            return;
        }

        links.Add(new Link(file.Path, target.Path, EdgeKind.Injects, $"`{type.SimpleName}` {verb} `{target.SimpleName}`"));
        List<TypeInfo> implementations = Implementations(names, target);
        if (implementations.Count == 1)
        {
            TypeInfo impl = implementations[0];
            foreach (TypeInfo part in names.Parts(impl).Where(p => p.Path != file.Path))
            {
                links.Add(new Link(file.Path, part.Path, EdgeKind.Injects, $"`{type.SimpleName}` {verb} `{target.SimpleName}` → `{impl.SimpleName}`"));
            }
        }
        else
        {
            foreach (TypeInfo impl in implementations)
            {
                links.Add(new Link(file.Path, impl.Path, EdgeKind.Possible,
                    $"`{type.SimpleName}` {verb} `{target.SimpleName}`, which has {implementations.Count} implementations: `{impl.SimpleName}` is one"));
            }
        }
    }

    internal static List<TypeInfo> Implementations(Names names, TypeInfo contract) => names.Implementations(contract);

    /// <summary>What a field of this type stands for: the type itself, and an interface's one implementation.</summary>
    private static IEnumerable<TypeInfo> Services(Names names, CSharpFile file, TypeRef declared)
    {
        if (Wrappers.Contains(declared.Name) || names.Resolve(declared, file) is not { } target)
        {
            yield break;
        }

        yield return target;
        if (target.IsInterface && Implementations(names, target) is [var only])
        {
            yield return only;
        }
    }

    /// <summary>
    /// The page a requested path names: "/Orders/Edit/5" and "/Orders/Edit?x=1" are page `/Orders/Edit`. Trailing
    /// segments are dropped only when they are values (digits, or an interpolated hole), never a word.
    /// </summary>
    private static PageRoute? RequestedPage(List<PageRoute> pages, string request)
    {
        string path = request.Split('?', '#')[0];
        Dictionary<string, PageRoute> byRoute = PageLookup.For(pages).ByRoute;
        while (true)
        {
            string clean = path.TrimEnd('/');
            if (clean.EndsWith("/Index", StringComparison.OrdinalIgnoreCase))
            {
                clean = clean[..^"/Index".Length];
            }

            if (byRoute.GetValueOrDefault(clean.Length == 0 ? "/" : clean) is { } page)
            {
                return page;
            }

            int cut = clean.LastIndexOf('/');
            string last = cut < 0 ? "" : clean[(cut + 1)..];
            if (cut <= 0 || !(last.Contains("{}", StringComparison.Ordinal) || last.Any(char.IsDigit)))
            {
                return null;
            }

            path = clean[..cut];
        }
    }
}
