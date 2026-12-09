using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Lumen.Domain;

namespace Lumen.Roslyn.Slicing;

/// <summary>Knobs for the slicer, tuned on the fixture and on real changes.</summary>
public sealed record SlicerOptions
{
    /// <summary>How many links growth follows from a seed.</summary>
    public int DepthCap { get; init; } = 6;

    /// <summary>Above this many files or open lines, a page or controller slice is split into sub-sections by handler or action.</summary>
    public int SectionFiles { get; init; } = 10;

    public int SectionLines { get; init; } = 400;

    /// <summary>
    /// A page whose slice holds only its own files, with at most this many lines to read, joins the other such pages of
    /// its folder in one slice ("Contacts · 6 pages") instead of standing alone.
    /// </summary>
    public int ThinPageLines { get; init; } = 150;
}

/// <summary>What the slicer needs to know about one changed file.</summary>
public sealed record ChangedFileFacts(string Path, FileChangeKind Kind, IReadOnlySet<int> ChangedHeadLines, int ChangedLines, bool AllMechanical, int OpenLines);

/// <summary>
/// Turns a change into slices, each changed file in exactly one of them:
/// <list type="bullet">
/// <item>a feature slice per changed entry point (Razor page, WebForms page, controller, minimal API, hosted service,
/// middleware, filter), grown along membership links with a depth cap;</item>
/// <item>shared groups: code two or more slices reach, grouped by what uses what and named after the file at the top;</item>
/// <item>groups: changed code no changed entry point reaches, grown from the files nothing else in the change uses;</item>
/// <item>Unlinked (used outside this change, or nothing uses it) for single files with nothing to stand beside;</item>
/// <item>supporting groups for what is not linked code: site-wide files and startup, styles, docs, build and config,
/// infrastructure, loose tests;</item>
/// <item>Deleted files, and Mechanical only for files whose every change is proven mechanical.</item>
/// </list>
/// </summary>
public static class Slicer
{
    public const string Version = "slicer/4";

    private static readonly string[] SiteWideNames = ["_Layout", "_ViewImports", "_ViewStart"];

    private static readonly HashSet<string> TestAttributes = new(StringComparer.Ordinal)
    {
        "Fact", "Theory", "Test", "TestMethod", "TestCase", "DataTestMethod", "SkippableFact", "SkippableTheory",
    };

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

        // Deleted files have nothing at head to link from, so they are set aside and listed together at the end; a
        // deleted test is a deletion, not a test to place.
        List<ChangedFileFacts> deleted = changes.Where(c => c.Kind == FileChangeKind.Deleted).ToList();
        changes = [.. changes.Where(c => c.Kind != FileChangeKind.Deleted)];
        List<Seed> seeds = Seeds(index, changes);
        if (seeds.Count == 0 && deleted.Count == 0 && !changes.Any(c => IsCode(index, c.Path)))
        {
            return SliceResult.Fallback("No changed code the slicer reads (C#, Razor, scripts, styles or WebForms): showing the file list.", stopwatch.Elapsed);
        }

        Work work = new Work(graph, changes, options, cancellationToken);
        return work.Run(seeds, deleted) with { Duration = stopwatch.Elapsed };
    }

    /// <summary>Files the link resolver reads: the ones a slice can be grown through.</summary>
    private static bool IsCode(RepositoryIndex index, string path) =>
        index.CSharp.ContainsKey(path) || index.Razor.ContainsKey(path) || index.Scripts.ContainsKey(path) || index.WebForms.ContainsKey(path) || index.Styles.ContainsKey(path);

    // ---------------------------------------------------------------- the work

    /// <summary>A slice being built.</summary>
    private sealed class Draft(SliceKind kind, string key)
    {
        public SliceKind Kind { get; } = kind;

        /// <summary>What the slice is, for its id: a seed's key, a group's top file, a supporting group's name.</summary>
        public string Key { get; } = key;

        public string Title { get; set; } = "";

        public string SeedPath { get; set; } = "";

        public Seed? Seed { get; set; }

        public string Caption { get; set; } = "";

        /// <summary>The file a shared group or a group is named after.</summary>
        public string? Lead { get; set; }

        public List<SliceFile> Files { get; } = [];

        /// <summary>For a shared group: the slices that use it.</summary>
        public HashSet<int> Users { get; } = [];

        public Dictionary<string, Link?> Reached { get; set; } = new(StringComparer.Ordinal);

        public bool Dropped { get; set; }
    }

    /// <summary>
    /// One round of "seed and grow": each seed's reach, the files exactly one seed reaches (its own), and the files two
    /// or more reach (shared), with the seeds that reach each shared file directly rather than through other shared code.
    /// </summary>
    private sealed record Parts(
        List<Dictionary<string, Link?>> Reached,
        Dictionary<string, int> Owner,
        HashSet<string> Shared,
        Dictionary<string, List<int>> Users,
        Dictionary<string, Link> Via);

    private sealed class Work(LinkGraph graph, IReadOnlyList<ChangedFileFacts> changes, SlicerOptions options, CancellationToken cancellationToken)
    {
        private readonly RepositoryIndex _index = graph.Index;
        private readonly Dictionary<string, ChangedFileFacts> _changed = changes.ToDictionary(c => c.Path, StringComparer.Ordinal);
        private readonly List<Draft> _drafts = [];
        private readonly Dictionary<string, int> _home = new(StringComparer.Ordinal);
        private readonly List<SliceEdge> _edges = [];

        public SliceResult Run(List<Seed> seeds, List<ChangedFileFacts> deleted)
        {
            EntryPoints(seeds);
            Leftovers();
            MergeThinPages();
            Tests();
            Supporting();
            return Emit(deleted);
        }

        // ------------------------------------------------------------ 1. entry points and what they share

        private void EntryPoints(List<Seed> seeds)
        {
            // Tests are placed afterwards, beside what they test: growth never reaches them. A layout, view imports or
            // the composition root is every page's, so no page takes it (a script selecting an id the layout declares
            // reaches the layout, and stops there).
            HashSet<string> eligible = changes.Select(c => c.Path).Where(p => !TestPaths.IsTest(p) && !IsEveryPages(p)).ToHashSet(StringComparer.Ordinal);
            Parts parts = Split(seeds, eligible, []);
            List<int> at = new List<int>();
            for (int i = 0; i < seeds.Count; i++)
            {
                at.Add(Add(new Draft(SliceKind.Feature, seeds[i].Key) { Title = seeds[i].Title, Seed = seeds[i], SeedPath = seeds[i].Key, Reached = parts.Reached[i] }));
            }

            foreach ((string file, int owner) in parts.Owner.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                Seed seed = seeds[owner];
                bool own = seed.Files.Contains(file);
                Link? via = own ? null : parts.Reached[owner].GetValueOrDefault(file);
                Place(at[owner], file, own ? seed.Why : via?.Reason ?? "reached from the entry point", via);
            }

            SharedGroups(parts, at);
        }

        /// <summary>
        /// Grows every seed, stopping at <paramref name="walls"/> and at shared files, until nothing moves. A file two
        /// seeds reach is shared, and growth stops there, so what is reachable only through shared code is shared too
        /// instead of belonging to every slice above it. A file one seed reaches itself and another only through shared
        /// code stays shared: both depend on it. With <paramref name="only"/>, growth passes through those files alone:
        /// "uses" then means one changed file naming another.
        /// </summary>
        private Parts Split(IReadOnlyList<Seed> seeds, HashSet<string> eligible, HashSet<string> walls, HashSet<string>? only = null)
        {
            Dictionary<string, int> own = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < seeds.Count; i++)
            {
                foreach (string file in seeds[i].Files)
                {
                    own.TryAdd(file, i);
                }
            }

            HashSet<string> shared = new HashSet<string>(StringComparer.Ordinal);
            List<Dictionary<string, Link?>> reached = [];
            Dictionary<string, List<int>> reachers = [];
            for (int round = 0; round < 24; round++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                HashSet<string> stops = new HashSet<string>(shared, StringComparer.Ordinal);
                stops.UnionWith(walls);
                reached = [.. seeds.Select(seed => Grow(graph, seed.Files.Concat(seed.Nodes), seed, options.DepthCap, stops, only))];
                reachers = new Dictionary<string, List<int>>(StringComparer.Ordinal);
                for (int i = 0; i < seeds.Count; i++)
                {
                    foreach (string file in reached[i].Keys.Where(f => eligible.Contains(f) && !own.ContainsKey(f)))
                    {
                        if (!reachers.TryGetValue(file, out List<int>? by))
                        {
                            reachers[file] = by = [];
                        }

                        by.Add(i);
                    }
                }

                List<string> more = reachers.Where(kv => kv.Value.Count >= 2 && !shared.Contains(kv.Key)).Select(kv => kv.Key).ToList();
                if (more.Count > 0)
                {
                    shared.UnionWith(more);
                    continue;
                }

                break;
            }

            // If the rounds ran out before settling, anything two seeds still reach is shared: never two homes.
            shared.UnionWith(reachers.Where(kv => kv.Value.Count >= 2).Select(kv => kv.Key));

            Dictionary<string, int> owner = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach ((string file, int i) in own.Where(kv => eligible.Contains(kv.Key)))
            {
                owner[file] = i;
            }

            foreach ((string file, List<int> by) in reachers.Where(kv => kv.Value.Count == 1 && !shared.Contains(kv.Key)))
            {
                owner[file] = by[0];
            }

            Dictionary<string, List<int>> users = shared.ToDictionary(f => f, f => reachers.GetValueOrDefault(f) ?? [], StringComparer.Ordinal);

            // What shared code reaches and no seed reaches directly is shared as well (a shared service's repository).
            Dictionary<string, Link> via = new Dictionary<string, Link>(StringComparer.Ordinal);
            if (shared.Count > 0)
            {
                // Grown from the shared files the seeds reach themselves, so the rest get the link that leads to them.
                List<string> direct = shared.Where(f => users[f].Count > 0).OrderBy(f => f, StringComparer.Ordinal).ToList();
                foreach ((string? node, Link? link) in Grow(graph, direct.Count > 0 ? direct : shared.OrderBy(f => f, StringComparer.Ordinal), null, options.DepthCap, walls, only))
                {
                    if (link is null || !eligible.Contains(node) || owner.ContainsKey(node))
                    {
                        continue;
                    }

                    if (shared.Add(node))
                    {
                        users[node] = [];
                    }

                    if (users[node].Count == 0)
                    {
                        via[node] = link;
                    }
                }
            }

            return new Parts(reached, owner, shared, users, via);
        }

        /// <summary>
        /// Shared files as groups a reviewer reads once each. A shared file no other shared file uses is the top of a
        /// group, and what only it reaches goes with it; what several tops reach forms a group of its own. Groups the same
        /// set of slices use are read together.
        /// </summary>
        private void SharedGroups(Parts parts, List<int> draftOf)
        {
            // A proven-mechanical file is never worth a shared group: it is listed under Mechanical only.
            List<string> files = parts.Shared.Where(f => !_changed[f].AllMechanical).OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (files.Count == 0)
            {
                return;
            }

            // "Uses" is one shared file naming another. Passing through unchanged code would tie everything to
            // everything: a seeder or a composition root names half the repository.
            HashSet<string> set = files.ToHashSet(StringComparer.Ordinal);
            HashSet<string> stops = new HashSet<string>(parts.Shared, StringComparer.Ordinal);
            stops.UnionWith(_home.Keys);
            Dictionary<string, List<string>> uses = files.ToDictionary(
                f => f,
                f => Grow(graph, [f], null, options.DepthCap, stops, set).Keys.Where(k => k != f && set.Contains(k)).ToList(),
                StringComparer.Ordinal);

            // Except for a file only shared code reaches, and only through unchanged code: it goes with what reaches it.
            HashSet<string> named = uses.Values.SelectMany(v => v).ToHashSet(StringComparer.Ordinal);
            HashSet<string> orphans = files.Where(f => parts.Users[f].Count == 0 && !named.Contains(f)).ToHashSet(StringComparer.Ordinal);
            if (orphans.Count > 0)
            {
                foreach (string file in files.Where(f => !orphans.Contains(f)))
                {
                    uses[file].AddRange(Grow(graph, [file], null, options.DepthCap, stops).Keys.Where(k => orphans.Contains(k) && !uses[file].Contains(k)));
                }
            }

            List<string> tops = Tops(files, uses);
            Dictionary<string, SortedSet<string>> owners = files.ToDictionary(f => f, _ => new SortedSet<string>(StringComparer.Ordinal), StringComparer.Ordinal);
            foreach (string top in tops)
            {
                foreach (string file in Closure(top, uses))
                {
                    owners[file].Add(top);
                }
            }

            // Then by who uses them: groups the same slices use are one group.
            List<(List<string> Files, SortedSet<int> Users)> groups = new List<(List<string> Files, SortedSet<int> Users)>();
            foreach (IGrouping<string, string> group in files.GroupBy(f => string.Join('|', owners[f]), StringComparer.Ordinal))
            {
                SortedSet<int> users = new SortedSet<int>(group.SelectMany(f => parts.Users[f]).Select(i => draftOf[i]));
                int same = users.Count == 0 ? -1 : groups.FindIndex(g => g.Users.SetEquals(users));
                if (same >= 0)
                {
                    groups[same].Files.AddRange(group);
                }
                else
                {
                    groups.Add(([.. group], users));
                }
            }

            foreach ((List<string> members, SortedSet<int> users) in groups)
            {
                // Named after its behaviour rather than its data, then after what most slices use.
                string lead = members.OrderBy(LeadRank).ThenByDescending(f => parts.Users[f].Count).ThenByDescending(f => _changed[f].OpenLines).ThenBy(f => f, StringComparer.Ordinal).First();
                Draft draft = new Draft(SliceKind.Shared, lead) { Lead = lead };
                draft.Users.UnionWith(users);
                int at = Add(draft);
                foreach (string file in members)
                {
                    List<int> by = parts.Users[file].Select(i => draftOf[i]).Distinct().ToList();
                    Link? link = parts.Via.GetValueOrDefault(file);
                    Place(at, file, by.Count > 1 ? UsedBy(by) : by.Count == 1 ? $"{UsedBy(by)} and by shared code" : link is not null ? $"{link.Reason} (shared code)" : "used by shared code", link);
                }
            }
        }

        /// <summary>The files no other file in the set uses; a ring of files that only use each other gets its leading file.</summary>
        private List<string> Tops(List<string> files, Dictionary<string, List<string>> uses)
        {
            HashSet<string> used = uses.Values.SelectMany(v => v).ToHashSet(StringComparer.Ordinal);
            List<string> tops = files.Where(f => !used.Contains(f)).ToList();
            HashSet<string> covered = tops.SelectMany(t => Closure(t, uses)).ToHashSet(StringComparer.Ordinal);
            foreach (string file in files.OrderBy(LeadRank).ThenBy(f => f, StringComparer.Ordinal))
            {
                if (covered.Add(file))
                {
                    tops.Add(file);
                    covered.UnionWith(Closure(file, uses));
                }
            }

            return tops;
        }

        private static List<string> Closure(string start, Dictionary<string, List<string>> uses)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal) { start };
            List<string> order = new List<string> { start };
            for (int i = 0; i < order.Count; i++)
            {
                foreach (string next in uses.GetValueOrDefault(order[i]) ?? [])
                {
                    if (seen.Add(next))
                    {
                        order.Add(next);
                    }
                }
            }

            return order;
        }

        // ------------------------------------------------------------ 2. changed code no entry point reaches

        /// <summary>
        /// Code no changed entry point reaches is grown the same way, from the files nothing else in the change uses: a
        /// refactored service brings the code under it, and what several such files use is shared between them. Only a
        /// file with nothing to stand beside stays in Unlinked.
        /// </summary>
        private void Leftovers()
        {
            List<string> leftover = changes
                .Where(c => IsCode(_index, c.Path) && !_home.ContainsKey(c.Path) && !c.AllMechanical && !TestPaths.IsTest(c.Path) && !IsSiteWide(c.Path))
                .Select(c => c.Path).OrderBy(p => p, StringComparer.Ordinal).ToList();
            if (leftover.Count == 0)
            {
                return;
            }

            HashSet<string> set = leftover.ToHashSet(StringComparer.Ordinal);
            HashSet<string> walls = _home.Keys.ToHashSet(StringComparer.Ordinal);
            HashSet<string> stops = new HashSet<string>(set, StringComparer.Ordinal);
            stops.UnionWith(walls);
            Dictionary<string, List<string>> uses = leftover.ToDictionary(
                f => f,
                f => Grow(graph, [f], null, options.DepthCap, stops, set).Keys.Where(k => k != f && set.Contains(k)).ToList(),
                StringComparer.Ordinal);
            List<string> tops = Tops(leftover, uses);
            List<Seed> seeds = tops.Select(t => new Seed(t, TypeTitle(t), null, [t], "nothing else in this change uses it")).ToList();
            Parts parts = Split(seeds, set, walls, set);

            List<int> at = new List<int>();
            List<int> singles = new List<int>();
            for (int i = 0; i < seeds.Count; i++)
            {
                int owned = parts.Owner.Count(kv => kv.Value == i);
                bool usesShared = parts.Users.Any(kv => kv.Value.Contains(i) && !_changed[kv.Key].AllMechanical);
                if (owned <= 1 && !usesShared)
                {
                    at.Add(-1);
                    singles.Add(i);
                    continue;
                }

                at.Add(Add(new Draft(SliceKind.Group, seeds[i].Key) { Lead = seeds[i].Key, Seed = seeds[i], SeedPath = seeds[i].Key, Reached = parts.Reached[i] }));
            }

            foreach ((string file, int owner) in parts.Owner.Where(kv => at[kv.Value] >= 0).OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                if (seeds[owner].Key == file)
                {
                    int callers = OutsideCallers(file);
                    string where = WhereUsed(file, callers);
                    _drafts[at[owner]].Caption = where;
                    Place(at[owner], file, where, null, callers);
                }
                else
                {
                    Link? via = parts.Reached[owner].GetValueOrDefault(file);
                    Place(at[owner], file, via?.Reason ?? "used by the code above", via);
                }
            }

            SharedGroups(parts, at);

            foreach (int i in singles)
            {
                string file = seeds[i].Key;
                int callers = OutsideCallers(file);
                if (_index.Styles.ContainsKey(file))
                {
                    Place(Bucket(SliceKind.Supporting, "styles", "Styles", "stylesheets no changed page loads on its own"), file,
                        callers > 0 ? WhereUsed(file, callers) : "no view or stylesheet in the repository loads it", null, callers);
                    continue;
                }

                if (callers > 0)
                {
                    string where = WhereUsed(file, callers);
                    Place(Bucket(SliceKind.UnlinkedUsed, "unlinked-used", "Unlinked · used outside this change"), file,
                        where.StartsWith("reached from", StringComparison.Ordinal) ? where : "no changed page, handler or test reaches it", null, callers);
                    continue;
                }

                // Nothing names it (a mapping profile, a validator: found by convention). If everything it uses in this
                // change sits in one slice, it is read there.
                List<Link> into = graph.From(file).Where(l => l.MakesMembership && l.Kind != EdgeKind.Tests && _home.ContainsKey(LinkGraph.FileOf(l.To))).ToList();
                List<int> homes = into.Select(l => _home[LinkGraph.FileOf(l.To)]).Distinct().ToList();
                if (homes is [var only] && _drafts[only].Kind is SliceKind.Feature or SliceKind.Shared or SliceKind.Group)
                {
                    Place(only, file, $"{into[0].Reason}; nothing else uses it", into[0]);
                }
                else
                {
                    Place(Bucket(SliceKind.UnlinkedUnused, "unlinked-unused", "Unlinked · nothing uses it"), file, "nothing uses it", null);
                }
            }
        }

        /// <summary>Unchanged files that point at it: callers, a layout loading it, an unchanged test.</summary>
        private int OutsideCallers(string file) =>
            graph.To(file)
                .Where(l => l.Kind is not (EdgeKind.PageLink or EdgeKind.Possible) && !_changed.ContainsKey(LinkGraph.FileOf(l.From)))
                .Select(l => LinkGraph.FileOf(l.From)).Distinct(StringComparer.Ordinal).Count();

        /// <summary>"reached from page `Orders/Details`, unchanged", "used by 3 unchanged files", "nothing outside this change uses it".</summary>
        private string WhereUsed(string file, int callers)
        {
            List<string> above = EntryPointsAbove(file);
            return above.Count switch
            {
                0 when callers == 0 => "nothing outside this change uses it",
                0 when callers == 1 => "used by 1 unchanged file",
                0 => string.Create(CultureInfo.InvariantCulture, $"used by {callers} unchanged files"),
                <= 3 => $"reached from {JoinAnd(above)}, unchanged",
                _ => string.Create(CultureInfo.InvariantCulture, $"reached from {above.Count} unchanged entry points"),
            };
        }

        /// <summary>The unchanged pages, controllers and other entry points whose code leads to this file.</summary>
        private List<string> EntryPointsAbove(string start)
        {
            List<string> found = new List<string>();
            HashSet<string> keys = new HashSet<string>(StringComparer.Ordinal);
            HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal) { start };
            Queue<(string File, int Depth)> queue = new Queue<(string File, int Depth)>([(start, 0)]);
            int budget = 4000;
            while (queue.Count > 0 && budget-- > 0 && found.Count <= 3)
            {
                (string file, int depth) = queue.Dequeue();
                if (depth >= options.DepthCap)
                {
                    continue;
                }

                foreach (Link link in graph.To(file).Where(l => l.MakesMembership && l.Kind != EdgeKind.Tests))
                {
                    string from = LinkGraph.FileOf(link.From);
                    if (TestPaths.IsTest(from) || !seen.Add(from))
                    {
                        continue;
                    }

                    if (SeedFor(_index, from) is { } entry)
                    {
                        if (keys.Add(entry.Key))
                        {
                            found.Add(entry.Why);
                        }

                        continue;
                    }

                    queue.Enqueue((from, depth + 1));
                }
            }

            return found;
        }

        // ------------------------------------------------------------ 3. tests

        /// <summary>
        /// A test joins the one slice of what it tests: the class its name says (OrderServiceTests), else the pages it
        /// requests, else the most specific type it constructs (the one fewest slices reach), else what it uses. When that
        /// is spread over several slices the test is shared between them, never copied into each.
        /// </summary>
        private void Tests()
        {
            List<string> tests = changes.Where(c => TestPaths.IsTest(c.Path) && !_home.ContainsKey(c.Path) && !c.AllMechanical).Select(c => c.Path).OrderBy(p => p, StringComparer.Ordinal).ToList();
            List<string> helpers = new List<string>();
            List<string> loose = new List<string>();
            foreach (string test in tests)
            {
                if (!_index.CSharp.TryGetValue(test, out CSharpFile? cs))
                {
                    loose.Add(test);
                    continue;
                }

                if (!cs.Types.Any(t => t.Members.Any(m => m.Attributes.Any(TestAttributes.Contains))))
                {
                    helpers.Add(test);
                    continue;
                }

                if (!PlaceTest(test))
                {
                    loose.Add(test);
                }
            }

            // A test helper (a factory, a fake) goes with the one slice whose changed tests use it.
            foreach (string helper in helpers)
            {
                List<Link> users = graph.To(helper).Where(l => _home.ContainsKey(LinkGraph.FileOf(l.From)) && TestPaths.IsTest(LinkGraph.FileOf(l.From))).ToList();
                List<int> homes = users.Select(l => _home[LinkGraph.FileOf(l.From)]).Distinct().ToList();
                if (homes is [var only])
                {
                    Place(only, helper, users[0].Reason, users[0]);
                }
                else if (!PlaceTest(helper))
                {
                    loose.Add(helper);
                }
            }

            foreach (string test in loose)
            {
                Link? subject = graph.From(test).FirstOrDefault(l => l.Kind == EdgeKind.Tests);
                Place(Bucket(SliceKind.Supporting, "tests", "Other tests", "tests and test helpers not tied to code in this change"), test,
                    subject is null ? "no changed code is tied to it" : $"{subject.Reason}, which did not change", null);
            }
        }

        private bool PlaceTest(string test)
        {
            List<Link> links = graph.From(test).Where(l => l.Kind == EdgeKind.Tests).ToList();
            string name = Path.GetFileNameWithoutExtension(test);
            Link? named = name.LastIndexOf("Test", StringComparison.Ordinal) is > 0 and var at
                ? links.FirstOrDefault(l => l.Reason.StartsWith($"`{name}` tests `{name[..at]}`", StringComparison.Ordinal))
                : null;
            List<Link> requesting = links.Where(l => l.Reason.EndsWith("(requests it)", StringComparison.Ordinal)).ToList();
            List<Link> constructing = links.Where(l => l.Reason.EndsWith("(constructs it)", StringComparison.Ordinal)).ToList();
            foreach (List<Link> pool in new[] { named is null ? [] : [named], requesting, constructing, links })
            {
                List<(Link Link, List<int> Homes, int Spread)> candidates = pool.Select(l => (Link: l, Homes: HomesOf(l.To))).Where(c => c.Homes.Count > 0).Select(c => (c.Link, c.Homes, Spread: Spread(c.Homes))).ToList();
                if (candidates.Count == 0)
                {
                    continue;
                }

                int fewest = candidates.Min(c => c.Spread);
                List<(Link Link, List<int> Homes, int Spread)> chosen = candidates.Where(c => c.Spread == fewest).ToList();
                List<int> homes = chosen.SelectMany(c => c.Homes).Distinct().Order().ToList();
                Link why = chosen[0].Link;

                // It tests shared code: read with that code. Else its one slice, or the slices it is spread over.
                List<int> users = homes.Where(h => _drafts[h].Kind is SliceKind.Feature or SliceKind.Group).ToList();
                int only = homes.Count == 1 ? homes[0]
                    : homes.FindIndex(h => _drafts[h].Kind == SliceKind.Shared) is >= 0 and var shared ? homes[shared]
                    : users.Count <= 1 ? users.DefaultIfEmpty(homes[0]).First()
                    : -1;
                if (only >= 0)
                {
                    Place(only, test, chosen.First(c => c.Homes.Contains(only)).Link.Reason, chosen.First(c => c.Homes.Contains(only)).Link);
                    return true;
                }

                // Spread over several slices: one shared group for the tests of that same set of slices.
                int group = _drafts.FindIndex(d => d.Kind == SliceKind.Shared && !d.Dropped && d.Users.SetEquals(users));
                if (group < 0)
                {
                    Draft draft = new Draft(SliceKind.Shared, test) { Lead = test };
                    draft.Users.UnionWith(users);
                    group = Add(draft);
                }

                Place(group, test, why.Reason, why);
                return true;
            }

            return false;
        }

        /// <summary>How widely the tested code is used: a type in one slice says more about a test than one every slice shares.</summary>
        private int Spread(List<int> homes) => homes.Sum(h => _drafts[h].Kind == SliceKind.Shared ? Math.Max(2, _drafts[h].Users.Count) : 1);

        /// <summary>Where a tested file is read: its own slice when it changed, else every slice or group that reaches it.</summary>
        private List<int> HomesOf(string file)
        {
            if (_home.TryGetValue(file, out int home))
            {
                return _drafts[home].Kind is SliceKind.Feature or SliceKind.Shared or SliceKind.Group or SliceKind.UnlinkedUsed or SliceKind.UnlinkedUnused ? [home] : [];
            }

            if (_changed.ContainsKey(file))
            {
                return [];
            }

            return [.. Enumerable.Range(0, _drafts.Count).Where(i => _drafts[i] is { Kind: SliceKind.Feature or SliceKind.Group, Dropped: false } && _drafts[i].Reached.ContainsKey(file))];
        }

        // ------------------------------------------------------------ 4. what is not linked code

        private void Supporting()
        {
            foreach (ChangedFileFacts change in changes.Where(c => !_home.ContainsKey(c.Path)).OrderBy(c => c.Path, StringComparer.Ordinal))
            {
                string path = change.Path;
                if (change.AllMechanical)
                {
                    Place(Bucket(SliceKind.MechanicalOnly, "mechanical", "Mechanical only"), path, "every change is proven mechanical", null);
                }
                else if (IsSiteWide(path))
                {
                    Place(Bucket(SliceKind.Supporting, "site", "Site-wide and startup", "layouts, view imports, site-wide scripts and styles, and app startup"), path, SiteWideWhy(change), null, OutsideCallers(path));
                }
                else if (TestPaths.IsTest(path))
                {
                    Place(Bucket(SliceKind.Supporting, "tests", "Other tests", "tests and test helpers not tied to code in this change"), path, "no changed code is tied to it", null);
                }
                else if (IsCode(_index, path))
                {
                    Place(Bucket(SliceKind.UnlinkedUnused, "unlinked-unused", "Unlinked · nothing uses it"), path, "nothing uses it", null);
                }
                else
                {
                    (string key, string title, string caption, string why) = SupportingGroup(path);
                    Place(Bucket(SliceKind.Supporting, key, title, caption), path, why, null, OutsideCallers(path));
                }
            }
        }

        private HashSet<string>? _siteWide;

        /// <summary>
        /// Layouts and view imports, the composition root, and what a layout brings to every page: the scripts and
        /// styles it loads, the modules those import, the sources a loaded stylesheet is built from, and the partials
        /// and view components it renders. A page's own slice comes first: only what no page reaches lands here.
        /// </summary>
        private bool IsSiteWide(string path)
        {
            if (IsEveryPages(path))
            {
                return true;
            }

            if (_siteWide is null)
            {
                List<string> layouts = _index.Razor.Values.Where(v => v.IsLayout).Select(v => v.Path).Concat(_index.WebForms.Keys.Where(p => p.EndsWith(".master", StringComparison.OrdinalIgnoreCase))).ToList();
                HashSet<string> found = new HashSet<string>(StringComparer.Ordinal);
                Queue<string> queue = new Queue<string>(layouts);
                while (queue.Count > 0)
                {
                    string from = queue.Dequeue();
                    foreach (Link link in graph.From(from).Where(l => l.To.Length > 0
                        && l.Kind is EdgeKind.SiteWide or EdgeKind.Imports or EdgeKind.BuiltFrom or EdgeKind.UsesGlobal or EdgeKind.Partial or EdgeKind.ViewComponent or EdgeKind.Script))
                    {
                        if (found.Add(LinkGraph.FileOf(link.To)))
                        {
                            queue.Enqueue(LinkGraph.FileOf(link.To));
                        }
                    }
                }

                // A script or style tagged site-wide by any other route (a tag helper's script the layout uses).
                foreach (string loaded in graph.All.Where(l => l.Kind == EdgeKind.SiteWide && l.To.Length > 0).Select(l => LinkGraph.FileOf(l.To)).ToList())
                {
                    found.Add(loaded);
                }

                _siteWide = found;
            }

            return _siteWide.Contains(path);
        }

        /// <summary>A layout, <c>_ViewStart</c>, <c>_ViewImports</c>, a master page, or the composition root: site-wide by what it is.</summary>
        private bool IsEveryPages(string path)
        {
            string file = Path.GetFileName(path);
            string name = Path.GetFileNameWithoutExtension(file.Replace(".cshtml", "", StringComparison.OrdinalIgnoreCase));
            return file is "Program.cs" or "Startup.cs" || path.EndsWith(".master", StringComparison.OrdinalIgnoreCase)
                || (path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) && SiteWideNames.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)))
                || (_index.Razor.TryGetValue(path, out RazorFile? view) && (view.IsLayout || view.IsViewImports));
        }

        private string SiteWideWhy(ChangedFileFacts change)
        {
            string path = change.Path;
            if (graph.To(path).FirstOrDefault(l => l.Kind == EdgeKind.SiteWide) is { } loaded)
            {
                return $"{loaded.Reason}: site-wide";
            }

            if (_index.Razor.TryGetValue(path, out RazorFile? view) && (view.IsLayout || view.IsViewImports))
            {
                int views = graph.To(path).Where(l => l.Kind == EdgeKind.Layout).Select(l => LinkGraph.FileOf(l.From)).Distinct(StringComparer.Ordinal).Count();
                return views == 0 ? "site-wide: every page uses it"
                    : string.Create(CultureInfo.InvariantCulture, $"{(view.IsLayout ? "the layout of" : "applies to")} {views} {(views == 1 ? "view" : "views")}: site-wide");
            }

            // Brought in by something site-wide: a module the layout's script imports, the Sass a loaded stylesheet is built from.
            if (_siteWide is not null && graph.To(path).FirstOrDefault(l => l.MakesMembership && (_siteWide.Contains(LinkGraph.FileOf(l.From)) || IsSiteWide(LinkGraph.FileOf(l.From)))) is { } brought)
            {
                return $"{brought.Reason}: site-wide";
            }

            if (!_index.CSharp.TryGetValue(path, out CSharpFile? cs))
            {
                return "site-wide: every page uses it";
            }

            // The registrations it adds or changes say which slice each line belongs with.
            List<string> registered = cs.Registrations.Where(r => change.ChangedHeadLines.Contains(r.Line))
                .Select(r => _index.Named(r.Implementation) is [var type] && _home.TryGetValue(type.Path, out int home)
                    && _drafts[home] is { Dropped: false, Kind: SliceKind.Feature or SliceKind.Shared or SliceKind.Group } && TitleOf(home) != r.Implementation
                    ? $"`{r.Implementation}` ({TitleOf(home)})"
                    : $"`{r.Implementation}`")
                .Distinct(StringComparer.Ordinal).ToList();
            if (registered.Count > 4)
            {
                registered = [.. registered.Take(4), string.Create(CultureInfo.InvariantCulture, $"{registered.Count - 4} more")];
            }

            return registered.Count == 0 ? "app startup" : $"app startup; registers {JoinAnd(registered)}";
        }

        private static (string Key, string Title, string Caption, string Why) SupportingGroup(string path)
        {
            string lower = path.ToLowerInvariant();
            string file = Path.GetFileName(lower);
            string extension = Path.GetExtension(lower);
            string[] segments = lower.Split('/');
            if (extension is ".css" or ".scss" or ".sass" or ".less")
            {
                return ("styles", "Styles", "stylesheets no changed page loads on its own", "a stylesheet: not read for links");
            }

            if (extension is ".bicep" or ".tf" or ".tfvars" or ".yml" or ".yaml" || file.StartsWith("dockerfile", StringComparison.Ordinal) || file.StartsWith("docker-compose", StringComparison.Ordinal)
                || segments.Any(s => s is "infra" or "infrastructure" or "deploy" or "deployment" or ".github" or ".azuredevops" or "pipelines" or "k8s" or "helm"))
            {
                return ("infra", "Infrastructure and pipelines", "deployment, containers and CI", "infrastructure or pipeline: not code the slicer links");
            }

            if (extension is ".md" or ".mdx" or ".txt" or ".rst" or ".adoc" || segments[..^1].Any(s => s is "docs" or "doc" or "documentation")
                || file.StartsWith("readme", StringComparison.Ordinal) || file.StartsWith("changelog", StringComparison.Ordinal) || file.StartsWith("license", StringComparison.Ordinal))
            {
                return ("docs", "Docs", "documentation", "documentation");
            }

            if (extension is ".csproj" or ".vbproj" or ".fsproj" or ".props" or ".targets" or ".sln" or ".slnx" or ".json" or ".config" or ".xml" or ".editorconfig" or ".ruleset" or ".npmrc" or ".nvmrc"
                || file is ".gitignore" or ".gitattributes" or ".editorconfig" or ".dockerignore")
            {
                return ("config", "Build and config", "project files, settings and package lists", "build or configuration: not code the slicer links");
            }

            return ("other", "Other files", "files the slicer does not read for links", $"not read for links ({(extension.Length > 0 ? extension : file)})");
        }

        // ------------------------------------------------------------ 5. pages with nothing but themselves

        /// <summary>
        /// A change that touches the markup of many pages would give one single-file slice per page. Pages whose slice
        /// holds only their own files are read together, one slice per folder.
        /// </summary>
        private void MergeThinPages()
        {
            List<int> thin = Enumerable.Range(0, _drafts.Count)
                .Where(i => _drafts[i] is { Kind: SliceKind.Feature, Dropped: false, Seed: { Kind: SeedKind.RazorPage or SeedKind.WebFormsPage } seed } draft
                    && !seed.Key.StartsWith("area:", StringComparison.Ordinal)
                    && draft.Files.Count > 0 && draft.Files.All(f => seed.Files.Contains(f.Path))
                    && draft.Files.Sum(f => _changed[f.Path].OpenLines) <= options.ThinPageLines)
                .ToList();
            foreach (IGrouping<string, int> pages in thin.GroupBy(i => Folder(_drafts[i].Seed!.Key), StringComparer.Ordinal).Where(g => g.Count() >= 2))
            {
                List<int> members = pages.ToList();
                string title = string.Create(CultureInfo.InvariantCulture, $"{AreaTitle(pages.Key)} · {members.Count} pages");
                Seed seed = new Seed("area:" + pages.Key, title, _drafts[members[0]].Seed!.Kind, [.. members.SelectMany(i => _drafts[i].Seed!.Files)], "");
                Draft merged = new Draft(SliceKind.Feature, seed.Key) { Title = title, Seed = seed, SeedPath = pages.Key };
                int at = Add(merged);
                foreach (int i in members)
                {
                    Draft page = _drafts[i];
                    page.Dropped = true;
                    merged.Files.AddRange(page.Files);
                    foreach ((string? node, Link? link) in page.Reached)
                    {
                        merged.Reached.TryAdd(node, link);
                    }

                    foreach (SliceFile file in page.Files)
                    {
                        _home[file.Path] = at;
                    }

                    foreach (Draft other in _drafts.Where(d => d.Users.Remove(i)))
                    {
                        other.Users.Add(at);
                    }
                }

                // What only these pages shared now has one user: it is read with them.
                foreach (Draft shared in _drafts.Where(d => d is { Kind: SliceKind.Shared, Dropped: false } && d.Users.SetEquals([at])).ToList())
                {
                    shared.Dropped = true;
                    merged.Files.AddRange(shared.Files);
                    foreach (SliceFile file in shared.Files)
                    {
                        _home[file.Path] = at;
                    }
                }
            }
        }

        private static string Folder(string path) => path.Contains('/', StringComparison.Ordinal) ? path[..path.LastIndexOf('/')] : "";

        /// <summary>"src/Shop.Web/Areas/Admin/Pages/Products" → "Admin / Products"; the Pages folder itself → "Pages".</summary>
        private static string AreaTitle(string folder)
        {
            if (!("/" + folder + "/").Contains("/Pages/", StringComparison.Ordinal))
            {
                return Path.GetFileName(folder) is { Length: > 0 } name ? name : "Pages";
            }

            string[] parts = PageTitle(folder + "/_.cshtml").Split(" / ")[..^1];
            return parts.Length == 0 ? "Pages" : string.Join(" / ", parts);
        }

        // ------------------------------------------------------------ 6. the slices

        private SliceResult Emit(List<ChangedFileFacts> deleted)
        {
            // Names last: a group is named after its leading file and counts what ended up in it.
            foreach (Draft draft in _drafts.Where(d => !d.Dropped && d.Lead is not null))
            {
                int counted = draft.Files.Count(f => !TestPaths.IsTest(f.Path)) is > 0 and var code ? code : draft.Files.Count;
                draft.Title = counted > 1 ? string.Create(CultureInfo.InvariantCulture, $"{TypeTitle(draft.Lead!)} and {counted - 1} more") : TypeTitle(draft.Lead!);
            }

            foreach (Draft draft in _drafts.Where(d => d.Kind == SliceKind.Shared && !d.Dropped))
            {
                List<int> users = draft.Users.Where(i => !_drafts[i].Dropped).Order().ToList();
                draft.Caption = users.Count == 0 ? "used by shared code" : UsedBy(users);
            }

            List<Slice> slices = new List<Domain.Slice>();
            for (int i = 0; i < _drafts.Count; i++)
            {
                Draft draft = _drafts[i];
                if (draft.Dropped || draft.Files.Count == 0)
                {
                    continue;
                }

                List<SliceFile> files = draft.Files;
                if (draft.Kind == SliceKind.Feature && draft.Seed is { } seed && !seed.Key.StartsWith("area:", StringComparison.Ordinal))
                {
                    files = Sections(graph, seed, files, _changed, options);
                }

                List<string> uses = _drafts.Where(d => d.Kind == SliceKind.Shared && !d.Dropped && d.Files.Count > 0 && d.Users.Contains(i))
                    .Select(d => Domain.Slice.IdFor(SliceKind.Shared, d.Key)).ToList();
                bool entry = draft.Kind == SliceKind.Feature && draft.Seed is not null;
                slices.Add(new Domain.Slice(Domain.Slice.IdFor(draft.Kind, draft.Key), draft.Title, draft.Kind, draft.SeedPath,
                    [.. files.OrderBy(f => f.Order).ThenBy(f => f.Path, StringComparer.Ordinal)])
                {
                    Seed = entry ? draft.Seed!.Kind : null,
                    Sections = [.. files.Where(f => f.Section.Length > 0).Select(f => f.Section).Distinct().OrderBy(s => s is "Page" or "Controller" ? 0 : 1)],
                    PossibleLinks = entry
                        ? [.. draft.Reached.Keys.SelectMany(graph.From).Where(l => l.Kind == EdgeKind.Possible).Select(l => new SliceEdge(l.From, l.To, l.Reason, Possible: true)).Distinct()]
                        : [],
                    PageLinks = entry
                        ? [.. draft.Seed!.Files.SelectMany(graph.From).Where(l => l.Kind == EdgeKind.PageLink).Select(l => new SliceEdge(l.From, l.To, l.Reason)).Distinct()]
                        : [],
                    Caption = draft.Caption,
                    Uses = uses,
                });
            }

            if (deleted.Count > 0)
            {
                slices.Add(new Domain.Slice(Domain.Slice.IdFor(SliceKind.Deleted, "deleted"), "Deleted files", SliceKind.Deleted, "",
                    [.. deleted.Select(d => new SliceFile(d.Path, Order(_index, d.Path), "removed in this change")).OrderBy(f => f.Order).ThenBy(f => f.Path, StringComparer.Ordinal)]));
            }

            // Entry points, then code with none, then what they share, then the rest. Mechanical only is always last.
            Dictionary<SliceKind, int> rank = new Dictionary<SliceKind, int>
            {
                [SliceKind.Feature] = 0,
                [SliceKind.Group] = 1,
                [SliceKind.Shared] = 2,
                [SliceKind.UnlinkedUsed] = 3,
                [SliceKind.UnlinkedUnused] = 4,
                [SliceKind.Supporting] = 5,
                [SliceKind.Deleted] = 6,
                [SliceKind.MechanicalOnly] = 7,
            };
            string[] supporting = new[] { "site", "styles", "tests", "config", "infra", "docs", "other" };
            List<Slice> ordered = slices
                .OrderBy(s => rank[s.Kind])
                .ThenBy(s => s.Kind == SliceKind.Supporting ? Array.FindIndex(supporting, k => Domain.Slice.IdFor(SliceKind.Supporting, k) == s.Id) : 0)
                .ThenBy(s => s.Title, StringComparer.Ordinal)
                .ThenBy(s => s.Id, StringComparer.Ordinal)
                .ToList();
            return new SliceResult(ordered, [.. _edges.Distinct()]);
        }

        // ------------------------------------------------------------ helpers

        private int Add(Draft draft)
        {
            _drafts.Add(draft);
            return _drafts.Count - 1;
        }

        /// <summary>The one slice of its kind (Unlinked, Mechanical only, a supporting group), made when first needed.</summary>
        private int Bucket(SliceKind kind, string key, string title, string caption = "")
        {
            int at = _drafts.FindIndex(d => d.Kind == kind && d.Key == key);
            return at >= 0 ? at : Add(new Draft(kind, key) { Title = title, Caption = caption });
        }

        private void Place(int draft, string path, string why, Link? via, int callers = 0)
        {
            _drafts[draft].Files.Add(new SliceFile(path, Order(_index, path), why) { Members = ChangedMembers(_index, _changed[path]), OutsideCallers = callers });
            _home[path] = draft;
            if (via is not null)
            {
                _edges.Add(new SliceEdge(via.From, via.To, via.Reason));
            }
        }

        private string TitleOf(int draft) => _drafts[draft] is { Lead: { } lead } ? TypeTitle(lead) : _drafts[draft].Title;

        /// <summary>"used by Orders / Edit and Orders / Details", or "used by 5 slices".</summary>
        private string UsedBy(List<int> users) => users.Count <= 3
            ? "used by " + JoinAnd([.. users.Select(TitleOf)])
            : string.Create(CultureInfo.InvariantCulture, $"used by {users.Count} slices");

        private static string JoinAnd(List<string> items) => items.Count switch
        {
            0 => "",
            1 => items[0],
            _ => string.Join(", ", items.Take(items.Count - 1)) + " and " + items[^1],
        };

        /// <summary>The type a file is about (the one named like the file, else its first), or the file's name.</summary>
        private string TypeTitle(string path)
        {
            if (_index.CSharp.TryGetValue(path, out CSharpFile? cs) && cs.Types.Count > 0)
            {
                string stem = Path.GetFileName(path).Split('.')[0];
                return (cs.Types.FirstOrDefault(t => t.SimpleName == stem) ?? cs.Types.First(t => !t.Name.Contains('.', StringComparison.Ordinal))).SimpleName;
            }

            return Path.GetFileName(path);
        }

        /// <summary>Which file names a group: behaviour before data, code before tests.</summary>
        private int LeadRank(string path) => Role(_index, path) switch
        {
            NodeRole.Service => 0,
            NodeRole.PageModel => 1,
            NodeRole.Data => 2,
            NodeRole.View => 3,
            NodeRole.Script => 4,
            NodeRole.EntityOrInput => 5,
            NodeRole.Test => 7,
            _ => 6,
        };
    }

    // ---------------------------------------------------------------- seeds

    private sealed record Seed(string Key, string Title, SeedKind? Kind, IReadOnlyList<string> Files, string Why)
    {
        /// <summary>Member nodes growth starts from besides the files (a minimal API's route).</summary>
        public IReadOnlyList<string> Nodes { get; init; } = [];
    }

    private static List<Seed> Seeds(RepositoryIndex index, IReadOnlyList<ChangedFileFacts> changes)
    {
        Dictionary<string, Seed> seeds = new Dictionary<string, Seed>(StringComparer.Ordinal);
        foreach (ChangedFileFacts change in changes)
        {
            string path = change.Path;
            if (SeedFor(index, path) is { } seed)
            {
                seeds.TryAdd(seed.Key, seed);
                continue;
            }

            // Minimal-API routes whose lines changed: one slice per file that maps them.
            if (index.CSharp.TryGetValue(path, out CSharpFile? cs) && cs.MinimalApis.Where(r => change.ChangedHeadLines.Contains(r.Line)).Select(r => r.Route).Distinct().ToList() is { Count: > 0 } routes)
            {
                string title = routes.Count == 1 ? "Endpoint " + routes[0] : "Endpoints · " + Path.GetFileName(path);
                seeds.TryAdd($"{path}#endpoints", new Seed($"{path}#endpoints", title, SeedKind.MinimalApi, [path], "minimal API " + string.Join(", ", routes.Select(r => $"`{r}`"))));
            }
        }

        return [.. seeds.Values.OrderBy(s => s.Title, StringComparer.Ordinal).ThenBy(s => s.Key, StringComparer.Ordinal)];
    }

    /// <summary>The entry point a file is (or is the code-behind of): a Razor or WebForms page, a controller, a hosted service, middleware, a filter.</summary>
    private static Seed? SeedFor(RepositoryIndex index, string path)
    {
        if (path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cshtml.cs", StringComparison.OrdinalIgnoreCase))
        {
            string view = path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? path[..^3] : path;
            if (!index.Razor.TryGetValue(view, out RazorFile? razor) || razor.PageRoute is null)
            {
                return null;
            }

            string title = PageTitle(view);
            return new Seed(view, title, SeedKind.RazorPage, index.CSharp.ContainsKey(view + ".cs") ? [view, view + ".cs"] : [view], $"page `{title.Replace(" / ", "/", StringComparison.Ordinal)}`");
        }

        if (path.EndsWith(".aspx", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".aspx.cs", StringComparison.OrdinalIgnoreCase))
        {
            string page = path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) ? path[..^3] : path;
            return new Seed(page, Path.GetFileNameWithoutExtension(page), SeedKind.WebFormsPage, index.CSharp.ContainsKey(page + ".cs") ? [page, page + ".cs"] : [page], $"WebForms page `{Path.GetFileName(page)}`");
        }

        if (!index.CSharp.TryGetValue(path, out CSharpFile? cs) || TestPaths.IsTest(path))
        {
            return null;
        }

        foreach (TypeInfo type in cs.Types.Where(t => t.Kind is "class" or "record"))
        {
            SeedKind? kind = type switch
            {
                _ when type.IsController => SeedKind.ApiController,
                _ when type.DerivesFrom("BackgroundService") || type.DerivesFrom("IHostedService") => SeedKind.HostedService,
                _ when type.DerivesFrom("IMiddleware") || (type.Members.Any(m => m.Name is "Invoke" or "InvokeAsync") && type.Injected.Any(i => i.Name == "RequestDelegate")) => SeedKind.Middleware,
                _ when type.BaseTypes.Any(b => b.Name is "IPageFilter" or "IAsyncPageFilter" or "IActionFilter" or "IAsyncActionFilter" or "IResultFilter" or "IAsyncResultFilter" or "ActionFilterAttribute" or "IExceptionFilter" or "IAsyncExceptionFilter") => SeedKind.Filter,
                _ => (SeedKind?)null,
            };
            if (kind is { } k)
            {
                return new Seed(path, type.SimpleName, k, [path], $"{Describe(k)} `{type.SimpleName}`");
            }
        }

        return null;
    }

    private static string Describe(SeedKind kind) => kind switch
    {
        SeedKind.ApiController => "controller",
        SeedKind.HostedService => "hosted service",
        SeedKind.Middleware => "middleware",
        SeedKind.Filter => "filter",
        _ => "entry point",
    };

    public static string PageTitle(string viewPath)
    {
        string rooted = "/" + viewPath;
        int at = rooted.IndexOf("/Pages/", StringComparison.Ordinal);
        string relative = at < 0 ? Path.GetFileNameWithoutExtension(viewPath) : rooted[(at + "/Pages/".Length)..^".cshtml".Length];
        Match area = System.Text.RegularExpressions.Regex.Match(rooted, "/Areas/(?<a>[^/]+)/");
        string parts = (area.Success ? area.Groups["a"].Value + "/" : "") + relative;
        return string.Join(" / ", parts.Split('/'));
    }

    // ---------------------------------------------------------------- growth

    private static Dictionary<string, Link?> Grow(LinkGraph graph, IEnumerable<string> starts, Seed? seed, int depthCap, HashSet<string> stops, HashSet<string>? only = null)
    {
        Dictionary<string, Link?> reached = new Dictionary<string, Link?>(StringComparer.Ordinal);
        Queue<(string Node, int Depth)> queue = new Queue<(string Node, int Depth)>();
        foreach (string start in starts)
        {
            reached[start] = null;
            queue.Enqueue((start, 0));
        }

        while (queue.Count > 0)
        {
            (string node, int depth) = queue.Dequeue();
            if (depth >= depthCap || (depth > 0 && (StopsGrowth(graph, node, seed) || stops.Contains(LinkGraph.FileOf(node)) || (only is not null && !only.Contains(LinkGraph.FileOf(node))))))
            {
                continue;
            }

            foreach (Link link in graph.From(node).Where(l => l.MakesMembership && l.Kind != EdgeKind.Tests && l.To.Length > 0))
            {
                foreach (string target in new[] { link.To, LinkGraph.FileOf(link.To) }.Distinct(StringComparer.Ordinal))
                {
                    if (reached.TryAdd(target, link))
                    {
                        queue.Enqueue((target, depth + 1));
                    }
                }
            }

            // A file's handler members carry what the handlers use: walk them from the file.
            if (!node.Contains("::", StringComparison.Ordinal))
            {
                foreach (string member in graph.To(node).Where(l => l.From.StartsWith(node + "::", StringComparison.Ordinal)).Select(l => l.From))
                {
                    if (reached.TryAdd(member, null))
                    {
                        queue.Enqueue((member, depth));
                    }
                }
            }
        }

        return reached;
    }

    /// <summary>Layouts, view imports, the composition root and other pages are reached but never grown from.</summary>
    private static bool StopsGrowth(LinkGraph graph, string node, Seed? seed)
    {
        string file = LinkGraph.FileOf(node);
        string name = Path.GetFileNameWithoutExtension(file.Replace(".cshtml", "", StringComparison.Ordinal));
        if (SiteWideNames.Any(n => name.StartsWith(n, StringComparison.OrdinalIgnoreCase)) || Path.GetFileName(file) == "Program.cs" || Path.GetFileName(file) == "Startup.cs")
        {
            return true;
        }

        string view = file.EndsWith(".cshtml.cs", StringComparison.Ordinal) ? file[..^3] : file;
        return !(seed?.Files.Contains(file) ?? false) && graph.Index.Razor.TryGetValue(view, out RazorFile? razor) && razor.PageRoute is not null;
    }

    // ---------------------------------------------------------------- order, members, sections

    /// <summary>Reading order: entities and input models → data → services → page model → view → styles → script → tests.</summary>
    public static int Order(RepositoryIndex index, string path) => (int)Role(index, path);

    public static NodeRole Role(RepositoryIndex index, string path)
    {
        if (TestPaths.IsTest(path))
        {
            return NodeRole.Test;
        }

        string extension = Path.GetExtension(path).ToLowerInvariant();
        if (extension is ".cshtml" or ".aspx" or ".ascx" or ".master")
        {
            return NodeRole.View;
        }

        if (extension is ".js" or ".mjs")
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
    /// Changed members of a C# file: "Type.Member" for an edited member (a constructor is "Type.Type"), or just "Type"
    /// when the whole type is new. Nested types keep their outer type ("EditModel.InputModel.IsAdmin").
    /// </summary>
    public static IReadOnlyList<string> ChangedMembers(RepositoryIndex index, ChangedFileFacts change)
    {
        if (!index.CSharp.TryGetValue(change.Path, out CSharpFile? file))
        {
            return [];
        }

        List<string> found = new List<string>();
        List<TypeInfo> newTypes = file.Types.Where(t => Enumerable.Range(t.StartLine, t.EndLine - t.StartLine + 1).All(change.ChangedHeadLines.Contains)).ToList();
        foreach (TypeInfo type in file.Types)
        {
            // A new type that only holds data is listed as itself; a new type with behaviour lists its members.
            bool isData = !type.Members.Any(m => m.Kind == "method");
            if (newTypes.Contains(type) && isData)
            {
                if (!newTypes.Any(outer => outer != type && type.Name.StartsWith(outer.Name + ".", StringComparison.Ordinal)))
                {
                    found.Add(type.Name);
                }

                continue;
            }

            bool isNew = newTypes.Contains(type);
            foreach (MemberInfo member in type.Members.Where(m => m.Kind is not "field" && !(isNew && m.Kind == "constructor") && change.ChangedHeadLines.Any(l => l >= m.StartLine && l <= m.EndLine)))
            {
                found.Add($"{type.Name}.{(member.Kind == "constructor" ? type.SimpleName : member.Name)}");
            }
        }

        return [.. found.Distinct(StringComparer.Ordinal)];
    }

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
        List<string> models = new List<string> { model };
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
        HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal) { start };
        Queue<(string, int)> queue = new Queue<(string, int)>([(start, 0)]);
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
