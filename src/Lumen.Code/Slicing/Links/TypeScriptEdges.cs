using Lumen.Domain;

namespace Lumen.Code.Slicing.Links;

internal static class TypeScriptEdges
{
    internal static void TypeScriptLinks(RepositoryIndex index, List<Link> links)
    {
        if (index.TypeScript.Count == 0)
        {
            return;
        }

        ScriptModules modules = index.Modules;
        ScriptRequests requests = new(modules);
        ApiEndpoints endpoints = index.ApiEndpoints;
        HashSet<string> wholes = new(StringComparer.Ordinal);
        foreach (TypeScriptFile file in index.TypeScript.Values)
        {
            bool isTest = TestPaths.IsTest(file.Path);
            string fileName = Path.GetFileName(file.Path);
            foreach (ScriptDeclaration declaration in file.Declarations)
            {
                string from = isTest || declaration.Name.Length == 0 ? file.Path : NodeOf(file.Path, declaration.Name);
                string who = isTest ? Path.GetFileNameWithoutExtension(file.Path) : declaration.Name is "" or TypeScript.Modules.ModuleReader.Default ? fileName : declaration.Name;
                foreach (string reference in declaration.References)
                {
                    if (modules.Target(file.Path, reference) is not { } target || (isTest && target.Path == file.Path))
                    {
                        continue;
                    }

                    if (isTest)
                    {
                        links.Add(new Link(from, target.Path, TestPaths.IsTest(target.Path) ? EdgeKind.References : EdgeKind.Tests, $"`{who}` tests `{target.Name ?? Path.GetFileName(target.Path)}`"));
                        continue;
                    }

                    string to = target.Name is null ? target.Path : NodeOf(target.Path, target.Name);
                    if (to != from)
                    {
                        links.Add(new Link(from, to, EdgeKind.Imports, $"`{who}` uses `{(target.Name is null or "*" ? Path.GetFileName(target.Path) : target.Name)}`"));
                    }

                    if (target.Name == "*")
                    {
                        wholes.Add(target.Path);
                    }

                    if (target.Through is { } through)
                    {
                        links.Add(new Link(from, through, EdgeKind.Imports, $"`{who}` imports from `{ShortName(through)}`"));
                    }
                }

                foreach (string member in isTest ? [] : declaration.Members)
                {
                    links.Add(new Link(from, NodeOf(file.Path, member), EdgeKind.Imports, $"`{member}` is part of `{who}`"));
                }

                foreach (string module in declaration.LoadedModules)
                {
                    if (modules.Resolve(file.Path, module) is { } loaded && loaded != file.Path)
                    {
                        Whole(from, who, loaded, isTest);
                    }
                }

                if (!isTest)
                {
                    foreach (ScriptRequest request in requests.Of(file.Path, declaration).DistinctBy(r => r with { End = 0 }))
                    {
                        RequestLinks(endpoints, request, from, who, links);
                    }
                }
            }

            // import './orders.css'
            foreach (string module in file.Module.Imports.Where(i => i.Names.Count == 0).Select(i => i.Specifier).Except(file.Declarations.SelectMany(d => d.LoadedModules), StringComparer.Ordinal))
            {
                if (!isTest && modules.Resolve(file.Path, module) is { } loaded && loaded != file.Path)
                {
                    links.Add(new Link(file.Path, loaded, EdgeKind.Imports, $"`{fileName}` imports `{Path.GetFileName(loaded)}`", file.ImportLines[module]));
                }
            }
        }

        foreach (TypeScriptFile file in wholes.Select(w => index.TypeScript.GetValueOrDefault(w)).OfType<TypeScriptFile>())
        {
            links.AddRange(file.Declarations.Where(d => d.Name.Length > 0).Select(d => new Link(NodeOf(file.Path, "*"), NodeOf(file.Path, d.Name), EdgeKind.Imports, $"`{d.Name}` is in `{Path.GetFileName(file.Path)}`")));
        }

        void Whole(string from, string who, string loaded, bool isTest)
        {
            string reason = $"`{who}` {(isTest ? "tests" : "loads")} `{Path.GetFileName(loaded)}`";
            if (isTest || !index.TypeScript.ContainsKey(loaded))
            {
                links.Add(new Link(from, loaded, isTest ? EdgeKind.Tests : EdgeKind.Imports, reason));
                return;
            }

            wholes.Add(loaded);
            links.Add(new Link(from, NodeOf(loaded, "*"), EdgeKind.Imports, reason));
        }
    }

    private static void RequestLinks(ApiEndpoints endpoints, ScriptRequest request, string from, string who, List<Link> links)
    {
        (ApiEndpoint? certain, IReadOnlyList<ApiEndpoint> possible) = endpoints.Find(request);
        if (certain is not null)
        {
            links.Add(new Link(from, certain.Node, EdgeKind.Endpoint, $"`{who}` calls `{certain.Label}` (`{certain.Name}`)", request.Line));
        }
        else if (possible.Count is > 0 and <= ApiEndpoints.MaxPossible)
        {
            links.AddRange(possible.Select(e => new Link(from, e.Node, EdgeKind.Possible, $"`{who}` requests `{request.Verb ?? "?"} {(request.IsOpen ? "…" : "")}/{request.Path}`, which may be `{e.Label}` (`{e.Name}`)", request.Line)));
        }
    }

    internal static string NodeOf(string path, string declaration) => $"{path}::{declaration}";

    /// <summary>"OrderList.tsx", and "orders/index.ts" for a name every folder has.</summary>
    internal static string ShortName(string path)
    {
        string name = Path.GetFileName(path);
        string[] parts = path.Split('/');
        return parts.Length > 1 && name.StartsWith("index.", StringComparison.Ordinal) ? $"{parts[^2]}/{name}" : name;
    }
}
