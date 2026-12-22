using System.Diagnostics;
using System.Globalization;
using Lumen.Domain;

namespace Lumen.Code.Slicing;

/// <summary>
/// Turns a change into slices, each changed file in exactly one of them:
/// <list type="bullet">
/// <item>a feature slice per changed entry point (Razor page, WebForms page, React page, controller, minimal API, hosted service,
/// middleware, filter), grown along membership links with a depth cap;</item>
/// <item>shared groups: code two or more slices reach, grouped by what uses what and named after the file at the top;</item>
/// <item>groups: changed code no changed entry point reaches, grown from the files nothing else in the change uses;</item>
/// <item>Unlinked (used outside this change, or nothing uses it) for single files with nothing to stand beside;</item>
/// <item>supporting groups for what is not linked code: site-wide files and startup, styles, docs, build and config,
/// infrastructure, loose tests;</item>
/// <item>Deleted files, and Mechanical only for files whose every change is proven mechanical.</item>
/// </list>
/// </summary>
public static partial class Slicer
{
    public const string Version = "slicer/5";

    private static readonly string[] SiteWideNames = ["_Layout", "_ViewImports", "_ViewStart"];

    /// <summary>The slicer's view of a change: changed head lines per file, and what folds, from the snapshot and its triage.</summary>
    public static List<ChangedFileFacts> Facts(PullRequestSnapshot snapshot, TriageResult? triage)
    {
        ILookup<string, HunkTriage> byPath = (triage?.Hunks ?? []).ToLookup(h => h.Path, StringComparer.Ordinal);
        return
        [
            .. snapshot.Files.Select(f =>
            {
                HashSet<int> lines = f.Hunks.SelectMany(h => h.Lines).Where(l => l.Kind == DiffLineKind.Added && l.NewNumber is not null).Select(l => l.NewNumber!.Value).ToHashSet();

                // A deletion has no head lines: the next head line marks where it happened.
                foreach (DiffHunk hunk in f.Hunks)
                {
                    int? next = null;
                    foreach (DiffLine line in hunk.Lines.Reverse())
                    {
                        if (line.NewNumber is { } n)
                        {
                            next = n;
                        }
                        else if (line.Kind == DiffLineKind.Removed && next is { } at)
                        {
                            lines.Add(at);
                        }
                    }
                }

                List<HunkTriage> hunks = byPath[f.Path].ToList();
                int changedLines = f.Additions + f.Deletions;
                bool allMechanical = f.Mechanical.IsMechanical || (hunks.Count > 0 && hunks.All(h => h.Fold == FoldKind.Mechanical));
                int open = hunks.Count == 0 ? (f.Mechanical.IsMechanical ? 0 : changedLines) : hunks.Where(h => h.Fold == FoldKind.Open).Sum(h => h.ChangedLines);
                return new ChangedFileFacts(f.Path, f.Kind, lines, changedLines, allMechanical, open);
            }),
        ];
    }

    public static SliceResult Slice(LinkGraph graph, IReadOnlyList<ChangedFileFacts> changes, SlicerOptions? options = null, CancellationToken cancellationToken = default)
    {
        options ??= new SlicerOptions();
        Stopwatch stopwatch = Stopwatch.StartNew();
        RepositoryIndex index = graph.Index;

        // A path is one file: a diff that names it twice (a malformed or hostile header) is read as its first entry.
        changes = [.. changes.DistinctBy(c => c.Path, StringComparer.Ordinal)];

        // Deleted files have nothing at head to link from, so they are set aside and listed together at the end; a
        // deleted test is a deletion, not a test to place.
        List<ChangedFileFacts> deleted = changes.Where(c => c.Kind == FileChangeKind.Deleted).ToList();
        changes = [.. changes.Where(c => c.Kind != FileChangeKind.Deleted)];
        List<Seed> seeds = Seeds(index, changes);
        if (seeds.Count == 0 && deleted.Count == 0 && !changes.Any(c => IsCode(index, c.Path)))
        {
            return SliceResult.Fallback("No changed code the slicer reads (C#, Razor, TypeScript, scripts, styles or WebForms): showing the file list.", stopwatch.Elapsed);
        }

        Work work = new(graph, changes, options, cancellationToken);
        return work.Run(seeds, deleted) with { Duration = stopwatch.Elapsed, Notice = UnreadNotice(index) };
    }

    private static string? UnreadNotice(RepositoryIndex index) => index.UnreadTypeScript switch
    {
        0 => null,
        1 => "1 TypeScript file could not be read, so its links are missing from these slices.",
        int count => string.Create(CultureInfo.InvariantCulture, $"{count} TypeScript files could not be read, so their links are missing from these slices."),
    };

    /// <summary>Files the link resolver reads: the ones a slice can be grown through.</summary>
    private static bool IsCode(RepositoryIndex index, string path) =>
        index.CSharp.ContainsKey(path) || index.Razor.ContainsKey(path) || index.Scripts.ContainsKey(path) || index.WebForms.ContainsKey(path) || index.Styles.ContainsKey(path) || index.TypeScript.ContainsKey(path);

    /// <summary>Reading order: entities and input models → data → services → page model → view → styles → script → tests.</summary>
    public static int Order(RepositoryIndex index, string path) => (int)Role(index, path);

    public static NodeRole Role(RepositoryIndex index, string path)
    {
        if (TestPaths.IsTest(path))
        {
            return NodeRole.Test;
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".cshtml" or ".aspx" or ".ascx" or ".master" or ".tsx" or ".jsx")
        {
            return NodeRole.View;
        }

        if (extension is ".js" or ".mjs" or ".ts" or ".mts" or ".cts")
        {
            return NodeRole.Script;
        }

        if (extension is ".css" or ".scss" or ".sass" or ".less")
        {
            return NodeRole.Style;
        }

        if (extension != ".cs")
        {
            return NodeRole.Config;
        }

        if (path.EndsWith(".cshtml.cs", StringComparison.Ordinal) || path.EndsWith(".aspx.cs", StringComparison.Ordinal) || path.EndsWith(".ascx.cs", StringComparison.Ordinal))
        {
            return NodeRole.PageModel;
        }

        IReadOnlyList<TypeInfo> types = index.CSharp.TryGetValue(path, out CSharpFile? file) ? file.Types : [];
        if (types.Any(t => t.DerivesFrom("PageModel") || t.DerivesFrom("Controller") || t.DerivesFrom("ControllerBase") || t.DerivesFrom("ViewComponent") || t.DerivesFrom("TagHelper")))
        {
            return NodeRole.PageModel;
        }

        if (types.Any(LinkResolver.IsDbContext) || types.Any(t => t.SimpleName.EndsWith("Repository", StringComparison.Ordinal)) || path.Contains("/Repositories/", StringComparison.Ordinal))
        {
            return NodeRole.Data;
        }

        if (path.Contains("/Entities/", StringComparison.Ordinal) || path.Contains("/Models/", StringComparison.Ordinal)
            || types.Any(t => t.SimpleName.EndsWith("Dto", StringComparison.Ordinal) || t.SimpleName.EndsWith("Input", StringComparison.Ordinal) || t.SimpleName.EndsWith("ViewModel", StringComparison.Ordinal) || t.Kind == "enum"))
        {
            return NodeRole.EntityOrInput;
        }

        return NodeRole.Service;
    }

    /// <summary>
    /// Changed declarations of a TypeScript file ("useOrders", "orderApi.list"), and changed members of a C# file: "Type.Member" for an edited member (a constructor is "Type.Type"), or just "Type"
    /// when the whole type is new. Nested types keep their outer type ("EditModel.InputModel.IsAdmin").
    /// </summary>
    public static IReadOnlyList<string> ChangedMembers(RepositoryIndex index, ChangedFileFacts change)
    {
        if (index.TypeScript.TryGetValue(change.Path, out TypeScriptFile? script))
        {
            // An object or class is named by the members that changed; loose statements have no name.
            return [.. script.Declarations.Where(d => d.Name.Length > 0 && d.Members.Count == 0 && Touches(change.ChangedHeadLines, d.StartLine, d.EndLine)).Select(d => d.Name)];
        }

        if (!index.CSharp.TryGetValue(change.Path, out CSharpFile? file))
        {
            return [];
        }

        List<string> found = new();
        HashSet<TypeInfo> newTypes = new(file.Types.Where(t => Enumerable.Range(t.StartLine, t.EndLine - t.StartLine + 1).All(change.ChangedHeadLines.Contains)), ReferenceEqualityComparer.Instance);
        HashSet<string> newNames = new(newTypes.Select(t => t.Name), StringComparer.Ordinal);
        foreach (TypeInfo type in file.Types)
        {
            // A new type that only holds data is listed as itself; a new type with behaviour lists its members.
            bool isData = !type.Members.Any(m => m.Kind == "method");
            bool isNew = newTypes.Contains(type);
            if (isNew && isData)
            {
                if (!InNewOuterType(type.Name, newNames))
                {
                    found.Add(type.Name);
                }

                continue;
            }

            foreach (MemberInfo member in type.Members.Where(m => m.Kind is not "field" && !(isNew && m.Kind == "constructor") && Touches(change.ChangedHeadLines, m.StartLine, m.EndLine)))
            {
                found.Add($"{type.Name}.{(member.Kind == "constructor" ? type.SimpleName : member.Name)}");
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal)];
    }

    /// <summary>Whether a nested type's outer type ("Outer" of "Outer.Inner") is itself new.</summary>
    private static bool InNewOuterType(string name, HashSet<string> newNames)
    {
        for (int dot = name.IndexOf('.', StringComparison.Ordinal); dot > 0; dot = name.IndexOf('.', dot + 1))
        {
            if (newNames.Contains(name[..dot]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether a changed line falls in [<paramref name="start"/>, <paramref name="end"/>], walking whichever is shorter.</summary>
    private static bool Touches(IReadOnlySet<int> lines, int start, int end) =>
        end - start < lines.Count ? Enumerable.Range(start, Math.Max(0, end - start + 1)).Any(lines.Contains) : lines.Any(l => l >= start && l <= end);

    /// <summary>
    /// A large page or controller slice, split by what each handler or action reaches. A file one of them reaches goes
    /// to that sub-section; one several reach (or none) stays with the page.
    /// </summary>
    private static List<SliceFile> Sections(LinkGraph graph, Seed seed, List<SliceFile> files, Dictionary<string, ChangedFileFacts> changed, SlicerOptions options)
    {
        int openLines = files.Sum(f => changed[f.Path].OpenLines);
        if (seed.Kind is not (SeedKind.RazorPage or SeedKind.ApiController) || (files.Count <= options.SectionFiles && openLines <= options.SectionLines))
        {
            return files;
        }

        string? model = seed.Kind == SeedKind.RazorPage ? seed.Files.FirstOrDefault(f => f.EndsWith(".cs", StringComparison.Ordinal)) : seed.Files[0];
        if (model is null || !graph.Index.CSharp.TryGetValue(model, out CSharpFile? cs))
        {
            return files;
        }

        // A page model split across files (Detail.cshtml.cs, Detail.Compose.cshtml.cs) has handlers in each of them.
        List<string> models = new() { model };
        if (seed.Kind == SeedKind.RazorPage)
        {
            models.AddRange(seed.Files.SelectMany(graph.From).Where(l => l.Kind == EdgeKind.PageModel && l.To.EndsWith(".cs", StringComparison.Ordinal)).Select(l => l.To).Where(f => f != model).Distinct(StringComparer.Ordinal));
        }

        List<(string Node, string Name)> entries = models.Where(graph.Index.CSharp.ContainsKey)
            .SelectMany(f => graph.Index.CSharp[f].Types.SelectMany(t => t.Members.Where(m => LinkResolver.IsEntryMember(t, m)).Select(m => (Node: $"{f}::{t.SimpleName}.{m.Name}", m.Name))))
            .ToList();
        if (entries.Count < 2)
        {
            return files;
        }

        // What each one reaches on its own, and the scripts and views that call it.
        List<(string Name, HashSet<string> Reached, HashSet<string> Callers)> reach = entries.Select(e => (e.Name, Reached: Reach(graph, e.Node, options.DepthCap),
            Callers: graph.To(e.Node).Where(l => l.Kind == EdgeKind.Ajax).Select(l => LinkGraph.FileOf(l.From)).ToHashSet(StringComparer.Ordinal))).ToList();
        string own = seed.Kind == SeedKind.RazorPage ? "Page" : "Controller";
        List<SliceFile> split =
        [
            .. files.Select(f =>
            {
                if (seed.Files.Contains(f.Path))
                {
                    return f with { Section = own };
                }

                List<string> by = reach.Where(r => r.Reached.Contains(f.Path) || r.Callers.Contains(f.Path)).Select(r => r.Name).Distinct(StringComparer.Ordinal).ToList();
                return f with { Section = by is [var only] ? Trim(only) : own };
            }),
        ];

        // Everything under one heading is no split at all.
        return split.Select(f => f.Section).Distinct(StringComparer.Ordinal).Count() > 1 ? split : files;

        static string Trim(string handler) => handler.EndsWith("Async", StringComparison.Ordinal) ? handler[..^5] : handler;
    }

    private static HashSet<string> Reach(LinkGraph graph, string start, int depthCap)
    {
        HashSet<string> seen = new(StringComparer.Ordinal) { start };
        Queue<(string, int)> queue = new([(start, 0)]);
        while (queue.Count > 0)
        {
            (string node, int depth) = queue.Dequeue();
            if (depth >= depthCap)
            {
                continue;
            }

            foreach (Link link in graph.From(node).Where(l => l.MakesMembership && l.Kind is not (EdgeKind.Tests or EdgeKind.PageModel) && l.To.Length > 0 && !l.To.StartsWith(LinkGraph.FileOf(start), StringComparison.Ordinal)))
            {
                if (seen.Add(link.To))
                {
                    queue.Enqueue((link.To, depth + 1));
                }
            }
        }

        return seen;
    }
}
