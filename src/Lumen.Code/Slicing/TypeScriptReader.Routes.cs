using System.Text.RegularExpressions;
using Lumen.Code.TypeScript.Modules;

namespace Lumen.Code.Slicing;

internal static partial class TypeScriptReader
{
    private static readonly string[] RouterPackages = ["react-router", "react-router-dom"];

    private sealed partial class Reading
    {
        /// <summary>The routes that show a page. One with routes inside it shows a layout around them, and is no page.</summary>
        public List<ScriptRoute> Routes()
        {
            // Tables and menus have objects with a path and a component too.
            if (!module.Imports.Any(i => RouterPackages.Contains(i.Specifier)))
            {
                return [];
            }

            _routeNames = [.. module.Imports.Where(i => RouterPackages.Contains(i.Specifier)).SelectMany(i => i.Names).Where(n => n.Name == "Route").Select(n => n.Local)];
            _routeLists = RouteLists();
            List<ScriptRoute> routes = [];
            for (int i = 0; i < tree.Nodes.Count; i++)
            {
                if (IsRouteElement(i) && !HasRoutesInside(i))
                {
                    int opening = Opening(i);
                    int? shown = Attribute(opening, "element") ?? Attribute(opening, "Component") ?? Attribute(opening, "component");
                    Add(routes, i, shown, Attribute(opening, "lazy"));
                }
                else if (IsRouteObject(i) && IsInRoutes(i) && !(Property(i, "children") is { } children && Named(children).Any()))
                {
                    Add(routes, i, Property(i, "element") ?? Property(i, "Component") ?? Property(i, "component"), Property(i, "lazy"));
                }
            }

            return routes;
        }

        private void Add(List<ScriptRoute> routes, int route, int? shown, int? lazy)
        {
            List<string> components = shown is { } s ? Shown(s) : [];
            string? loaded = lazy is { } l ? Enumerable.Range(l, Math.Max(0, tree.Nodes[l].After - l))
                .Where(n => tree.Nodes[n].Kind == "call_expression" && tree.Child(n, "function") is { } f && tree.Nodes[f].Kind == "import" && tree.Child(n, "arguments") is not null)
                .Select(n => Named(tree.Child(n, "arguments")!.Value).Select(a => ModuleReader.Literal(tree, a)?.Text).FirstOrDefault()).FirstOrDefault(t => t is not null) : null;
            if (components.Count > 0 || loaded is not null)
            {
                routes.Add(new ScriptRoute(FullPath(route), components, loaded, LineOf(tree.Nodes[route].Start), LineOf(tree.Nodes[route].End)));
            }
        }

        private bool IsRouteElement(int node) => tree.Nodes[node].Kind is "jsx_element" or "jsx_self_closing_element"
            && tree.Child(Opening(node), "name") is { } name && _routeNames.Contains(Text(name));

        private bool IsRouteObject(int node) => tree.Nodes[node].Kind == "object" && (Property(node, "path") is not null || Property(node, "index") is not null)
            && (Property(node, "element") ?? Property(node, "Component") ?? Property(node, "component") ?? Property(node, "lazy") ?? Property(node, "children")) is not null;

        private HashSet<string> _routeNames = [];
        private HashSet<string> _routeLists = [];
        private readonly Dictionary<int, bool> _inRoutes = [];

        /// <summary>Names given to <c>createBrowserRouter(routes)</c> or <c>useRoutes(routes)</c>.</summary>
        private HashSet<string> RouteLists() => [.. Enumerable.Range(0, tree.Nodes.Count).Where(IsRouterCall).SelectMany(i => tree.Child(i, "arguments") is { } list ? Named(list).Take(1) : [])
            .Where(a => tree.Nodes[a].Kind == "identifier").Select(Text)];

        private bool IsRouterCall(int node) => tree.Nodes[node].Kind == "call_expression" && tree.Child(node, "function") is { } function
            && tree.Nodes[function].Kind is "identifier" or "member_expression" && Dotted(function) is { } callee && RouterCall().IsMatch(callee);

        /// <summary>
        /// A menu in the router's file has a path and a component too: a route is in what a router is given, or in a list
        /// named or typed as routes.
        /// </summary>
        private bool IsInRoutes(int node)
        {
            List<int> above = [];
            bool found = false;
            for (int at = node; at > 0 && !_inRoutes.TryGetValue(at, out found); at = tree.Nodes[at].Parent)
            {
                above.Add(at);
                if (IsRouterCall(at) || (tree.Nodes[at].Kind == "variable_declarator" && IsRouteList(at)))
                {
                    found = true;
                    break;
                }
            }

            above.ForEach(a => _inRoutes[a] = found);
            return found;
        }

        private bool IsRouteList(int declarator) => tree.Child(declarator, "name") is { } name
            && (_routeLists.Contains(Text(name)) || tree.TextOf(name).Contains("route", StringComparison.OrdinalIgnoreCase)
                || (tree.Child(declarator, "type") is { } type && tree.TextOf(type).Contains("RouteObject", StringComparison.Ordinal)));

        [GeneratedRegex(@"^(\w+\.)?(create\w*Router|useRoutes)$")]
        private static partial Regex RouterCall();

        private bool HasRoutesInside(int element) => tree.Nodes[element].Kind == "jsx_element"
            && Enumerable.Range(element + 1, Math.Max(0, tree.Nodes[element].After - element - 1)).Any(IsRouteElement);

        private int Opening(int element) => tree.Nodes[element].Kind == "jsx_element" ? tree.Children(element).FirstOrDefault(c => tree.Nodes[c].Kind == "jsx_opening_element", element) : element;

        /// <summary>An attribute's value without its braces.</summary>
        private int? Attribute(int opening, string name)
        {
            foreach (int attribute in tree.Children(opening).Where(c => tree.Nodes[c].Kind == "jsx_attribute"))
            {
                int[] parts = [.. Named(attribute)];
                if (parts.Length == 2 && tree.TextOf(parts[0]).SequenceEqual(name))
                {
                    return tree.Nodes[parts[1]].Kind == "jsx_expression" ? Named(parts[1]).Cast<int?>().FirstOrDefault() : parts[1];
                }
            }

            return null;
        }

        /// <summary>The components at the inside of an element: <c>OrdersPage</c> of <c>&lt;RequireAuth&gt;&lt;OrdersPage /&gt;&lt;/RequireAuth&gt;</c>.</summary>
        private List<string> Shown(int node)
        {
            node = Unwrapped(node);
            if (tree.Nodes[node].Kind is "identifier" or "member_expression")
            {
                return Dotted(node) is { } component ? [component] : [];
            }

            List<string> found = [];
            Stack<int> open = new([node]);
            while (open.Count > 0)
            {
                int at = open.Pop();
                if (tree.Nodes[at].Kind is "jsx_element" or "jsx_self_closing_element")
                {
                    int[] inside = tree.Nodes[at].Kind == "jsx_element" ? [.. Named(at).Where(c => tree.Nodes[c].Kind is "jsx_element" or "jsx_self_closing_element" or "jsx_expression" or "jsx_fragment")] : [];
                    if (inside.Length > 0)
                    {
                        Array.ForEach([.. inside.Reverse()], open.Push);
                    }
                    else if (tree.Child(Opening(at), "name") is { } name && Dotted(name) is { } component && (char.IsUpper(component[0]) || component.Contains('.', StringComparison.Ordinal)))
                    {
                        found.Add(component);
                    }

                    continue;
                }

                foreach (int child in Named(at).Reverse())
                {
                    open.Push(child);
                }
            }

            return [.. found.Distinct(StringComparer.Ordinal)];
        }

        private string FullPath(int route)
        {
            List<string> parts = [];
            for (int node = route; node > 0; node = tree.Nodes[node].Parent)
            {
                int? path = IsRouteElement(node) ? Attribute(Opening(node), "path") : IsRouteObject(node) ? Property(node, "path") : null;
                if (path is { } p && ModuleReader.Literal(tree, p)?.Text.Trim('/') is { Length: > 0 } text)
                {
                    parts.Add(text);
                }
            }

            parts.Reverse();
            return "/" + string.Join('/', parts);
        }
    }
}
