using System.Globalization;
using Lumen.Code.Slicing.Links;
using Lumen.Domain;

namespace Lumen.Code.Slicing;

public static partial class Slicer
{
    private sealed partial class Work
    {
        /// <summary>
        /// An endpoint is read with the page that calls it. A changed controller or minimal API loses its own slice when
        /// changed pages call what changed in it: one page takes the file into its slice, several share it.
        /// </summary>
        private List<Seed> PagesFirst(List<Seed> seeds)
        {
            List<Seed> pages = [.. seeds.Where(s => s.Kind == SeedKind.ReactPage)];
            if (pages.Count == 0)
            {
                return seeds;
            }

            Dictionary<string, List<(Seed Page, string Node)>> calls = new(StringComparer.Ordinal);
            foreach (Seed page in pages)
            {
                cancellationToken.ThrowIfCancellationRequested();
                foreach (string node in Grow(graph, page.Files, page, options.DepthCap, []).Where(r => r.Value is { Kind: EdgeKind.Endpoint } link && link.To == r.Key).Select(r => r.Key))
                {
                    string file = LinkGraph.FileOf(node);
                    if (!calls.TryGetValue(file, out List<(Seed, string)>? list))
                    {
                        calls[file] = list = [];
                    }

                    list.Add((page, node));
                }
            }

            List<Seed> kept = [];
            foreach (Seed seed in seeds)
            {
                if (seed.Kind is not (SeedKind.ApiController or SeedKind.MinimalApi) || !calls.TryGetValue(seed.Files[0], out List<(Seed Page, string Node)>? callers) || !IsReadWithPages(seed.Files[0], callers))
                {
                    kept.Add(seed);
                }
                else if (CallersOfChanges(seed.Files[0], callers).Select(c => c.Page).Distinct().ToList() is [var only])
                {
                    only.Whole.Add(seed.Files[0]);
                }
            }

            return kept;
        }

        private bool IsReadWithPages(string file, List<(Seed Page, string Node)> callers)
        {
            HashSet<string> called = callers.Select(c => c.Node).ToHashSet(StringComparer.Ordinal);
            HashSet<string> changedEndpoints = ChangedEndpoints(file);

            // Program.cs is every page's and joins no slice, so all that changed in it must be with a page already.
            return IsEveryPages(file) ? changedEndpoints.Count > 0 && changedEndpoints.All(called.Contains)
                : changedEndpoints.Count == 0 || changedEndpoints.Any(called.Contains);
        }

        /// <summary>The calls to endpoints that changed; all of them when what changed is around the endpoints.</summary>
        private List<(Seed Page, string Node)> CallersOfChanges(string file, List<(Seed Page, string Node)> callers)
        {
            HashSet<string> changed = ChangedEndpoints(file);
            return changed.Count == 0 ? callers : [.. callers.Where(c => changed.Contains(c.Node))];
        }

        private HashSet<string> ChangedEndpoints(string file) =>
            [.. _index.ApiEndpoints.In(file).Where(e => Touches(_changed[file].ChangedHeadLines, e.StartLine, e.EndLine)).Select(e => e.Node)];

        /// <summary>A router belongs to every page, unless all that changed in it is the route of one changed page.</summary>
        private void RouterLines(List<Seed> seeds, List<int> draftOf)
        {
            foreach (string router in _changed.Keys.Where(p => _index.TypeScript.ContainsKey(p) && _index.Modules.Routers.Contains(p) && !TestPaths.IsTest(p)).Order(StringComparer.Ordinal))
            {
                IReadOnlySet<int> lines = _changed[router].ChangedHeadLines;
                if (lines.Count == 0)
                {
                    continue;
                }

                List<int> pages = [.. Enumerable.Range(0, seeds.Count).Where(i => seeds[i].Kind == SeedKind.ReactPage && lines.All(l => _index.Modules.Pages[seeds[i].Key].Lines.Contains((router, l))))];
                if (pages is [var only])
                {
                    ScriptPage page = _index.Modules.Pages[seeds[only].Key];
                    Place(draftOf[only], router, $"maps {RoutesOf(page.Routes.Where(r => r.Router == router).Select(r => r.Route.Path))} to `{seeds[only].Title}`", null);
                }
            }
        }

        private string RouterWhy(ChangedFileFacts change)
        {
            List<string> routes = [.. _index.Modules.Pages.Values.Where(p => change.ChangedHeadLines.Any(l => p.Lines.Contains((change.Path, l))))
                .SelectMany(p => p.Routes.Where(r => r.Router == change.Path && Touches(change.ChangedHeadLines, r.Route.StartLine, r.Route.EndLine)).Select(r => r.Route.Path))];
            return routes.Count == 0 ? "maps routes to pages: site-wide" : $"maps routes to pages: site-wide; changes {RoutesOf(routes)}";
        }

        /// <summary>
        /// What every route shows or starts with: the file that mounts the router, and the layouts, guards and providers
        /// the routers use that no page uses itself.
        /// </summary>
        private HashSet<string> EveryRoutes()
        {
            HashSet<string> routers = _index.TypeScript.Count == 0 ? [] : _index.Modules.Routers;
            if (routers.Count == 0 || _index.Modules.Pages.Count == 0)
            {
                return [];
            }

            List<string> mounts = [.. routers.SelectMany(graph.Into).Select(l => LinkGraph.FileOf(l.From)).Distinct(StringComparer.Ordinal)
                .Where(f => _index.TypeScript.ContainsKey(f) && !TestPaths.IsTest(f) && !routers.Contains(f) && !graph.Into(f).Any())];
            HashSet<string> ofPages = Under(_index.Modules.Pages.Keys, routers);
            HashSet<string> found = Under(routers.Concat(mounts), ofPages);
            found.ExceptWith(ofPages);
            found.UnionWith(mounts);
            return found;
        }

        private HashSet<string> Under(IEnumerable<string> starts, HashSet<string> walls)
        {
            HashSet<string> seen = new(starts, StringComparer.Ordinal);
            Queue<string> queue = new(seen);
            while (queue.TryDequeue(out string? file))
            {
                foreach (string next in graph.OutOf(file).Where(l => l.Kind == EdgeKind.Imports).Select(l => LinkGraph.FileOf(l.To)))
                {
                    if (!walls.Contains(next) && seen.Add(next))
                    {
                        queue.Enqueue(next);
                    }
                }
            }

            return seen;
        }

        /// <summary>vite.config.ts, playwright.config.ts, vite-env.d.ts: tools find these by name.</summary>
        private bool IsToolConfig(string path) =>
            _index.TypeScript.ContainsKey(path) && Path.GetFileNameWithoutExtension(path) is var name && (name.EndsWith(".config", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".d", StringComparison.OrdinalIgnoreCase));

        /// <summary>The slice of the C# endpoints these TypeScript files call, when that is one slice.</summary>
        private (int Draft, Link Via)? ApiSlice(IEnumerable<string> files)
        {
            List<Link> calls = [.. files.Where(_index.TypeScript.ContainsKey).SelectMany(graph.OutOf).Where(l => l.Kind == EdgeKind.Endpoint && _home.ContainsKey(LinkGraph.FileOf(l.To)))];
            return calls.Select(l => _home[LinkGraph.FileOf(l.To)]).Distinct().ToList() is [var only] && _drafts[only].Kind is SliceKind.Feature or SliceKind.Shared ? (only, calls[0]) : null;
        }

        /// <summary>Reading order from the page down: its components, hooks and API calls, then the C# from the endpoint to the data.</summary>
        private int PageFirst(string path, Seed page) => page.Files.Contains(path) ? 0 : Role(_index, path) switch
        {
            NodeRole.View => 1,
            NodeRole.Script => Path.GetFileName(path).StartsWith("use", StringComparison.Ordinal) ? 2 : 3,
            NodeRole.Style => 4,
            NodeRole.PageModel => 5,
            NodeRole.Service => 6,
            NodeRole.Data => 7,
            NodeRole.EntityOrInput => 8,
            NodeRole.Test => 9,
            _ => 10,
        };
    }
}
