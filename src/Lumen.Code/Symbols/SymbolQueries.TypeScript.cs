using Lumen.Code.Slicing.Links;
using Lumen.Code.Symbols.Web;
using Lumen.Code.TypeScript;
using Lumen.Code.TypeScript.Navigation;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Classification;

namespace Lumen.Code.Symbols;

public sealed partial class SymbolQueries
{
    /// <summary>Files searched between two reports of progress.</summary>
    private const int UsageBatch = 32;

    private const string PartialMembers = "Only uses whose type is written in the code are listed: types aren't worked out.";

    public static bool IsTypeScript(string path) => TypeScriptSource.IsTypeScript(path);

    // File semantics

    private async Task<FileSemantics?> TypeScriptFileAsync(string path, CancellationToken ct)
    {
        TsCode code = workspace.TypeScript;
        if (code.File(path, ct) is not { } file)
        {
            return null;
        }

        List<NavigableRun> runs = [];
        Dictionary<(string, int), SymbolPlace> places = [];
        foreach (TsName name in file.Names)
        {
            ct.ThrowIfCancellationRequested();
            if (code.TargetOf(file, name) is not { } target)
            {
                continue;
            }

            (int line, int column) = file.Lines.Position(name.Start);
            if (target.Package is { } package)
            {
                runs.Add(new NavigableRun(line, column, name.Length, NavigationTarget.Metadata, null, TextOf(file, name), package, CodeSymbolKind.Unknown));
                continue;
            }

            (string, int) key = (target.Path, target.Symbol?.Id ?? -1);
            if (!places.TryGetValue(key, out SymbolPlace? place))
            {
                places[key] = place = PlacesOf(code, target)[0];
            }

            runs.Add(new NavigableRun(line, column, name.Length, NavigationTarget.Source, place, TextOf(file, name), "", place.Kind));
        }

        foreach ((int start, int length) in file.Specifiers)
        {
            if (Loaded(code, file, start, length) is { } loaded)
            {
                (int line, int column) = file.Lines.Position(start);
                runs.Add(new NavigableRun(line, column, length, NavigationTarget.Link, FilePlace(loaded), Imports(file, loaded), "", CodeSymbolKind.File));
            }
        }

        foreach ((TsCallSite site, TsRequest request) in await RequestsInAsync(code, file, ct).ConfigureAwait(false))
        {
            (int line, int column) = file.Lines.Position(site.UrlStart);
            SymbolPlace place = EndpointPlace(request.Endpoint);
            runs.Add(new NavigableRun(line, column, OneLine(file, site.UrlStart, site.UrlLength), NavigationTarget.Link, place, Requests(file, request), "", place.Kind));
        }

        // One word that reads a prop and declares a variable goes to the prop.
        runs = [.. runs.OrderBy(r => r.Line).ThenBy(r => r.Column).DistinctBy(r => (r.Line, r.Column))];
        string project = workspace.ProjectFor(path) is { IsFallback: false } owner ? owner.File.Name : CodeWorkspace.FallbackProjectName;
        return new FileSemantics(path, project, [], runs, OutlineOf(file), []);
    }

    /// <summary>What a file declares at its top, the members of that, and the functions inside: a component's handlers.</summary>
    private List<OutlineEntry> OutlineOf(TsCodeFile file)
    {
        IReadOnlySet<int> changed = change.ChangedLines(file.Path);
        List<OutlineEntry> entries = [];
        Stack<int> open = new();
        foreach ((TsSymbol symbol, TsSpan span) in file.Symbols.Where(IsOutlined).SelectMany(s => s.Places.Select(p => (s, p))).OrderBy(s => s.p.From).ThenByDescending(s => s.p.To))
        {
            while (open.TryPeek(out int end) && end <= span.From)
            {
                open.Pop();
            }

            (int line, int column) = file.Lines.Position(span.Start);
            int last = file.Lines.Position(span.To).Line;
            bool isChanged = changed.Count > 0 && changed.Any(l => l >= line && l <= last);
            entries.Add(new OutlineEntry(symbol.Name, symbol.Kind, line, column, span.Length, last, open.Count, symbol.Detail, isChanged));
            open.Push(span.To);
        }

        return entries;

        bool IsOutlined(TsSymbol symbol) => symbol.Name.Length > 0 && symbol.Import is null
            && (symbol.IsTopLevel || symbol.Container >= 0 && file.Symbols[symbol.Container] is { Name.Length: > 0 } owner && IsOutlined(owner) || symbol.Kind == CodeSymbolKind.LocalFunction
                || symbol.Kind == CodeSymbolKind.Method && symbol.Container < 0 && symbol.Word == "function")
            && symbol.Kind is not (CodeSymbolKind.Unknown or CodeSymbolKind.TypeParameter or CodeSymbolKind.Parameter);
    }

    // Definition and hover

    private async Task<IReadOnlyList<DefinitionResult>> TypeScriptDefinitionAsync(string path, int line, int column, CancellationToken ct)
    {
        TsCode code = workspace.TypeScript;
        if (await TypeScriptAtAsync(code, path, line, column, ct).ConfigureAwait(false) is not { } at)
        {
            return [];
        }

        return at.Request is { } request ? [new DefinitionResult(EndpointPlace(request.Endpoint), false, "")]
            : at.Target is not { } target ? []
            : target.Package is { } package ? [new DefinitionResult(new SymbolPlace("", 0, 0, 0, "", target.Name is "*" or "default" ? package : target.Name, CodeSymbolKind.Unknown, "", false, false), true, package)]
            : [.. (target.Symbol is { Kind: CodeSymbolKind.Method or CodeSymbolKind.LocalFunction } ? PlacesOf(code, target)[..1] : PlacesOf(code, target)).Select(p => new DefinitionResult(p, false, ""))];
    }

    private async Task<HoverResult?> TypeScriptHoverAsync(string path, int line, int column, CancellationToken ct)
    {
        TsCode code = workspace.TypeScript;
        if (await TypeScriptAtAsync(code, path, line, column, ct).ConfigureAwait(false) is not { } at || (at.Target is null && at.Request is null))
        {
            return null;
        }

        if (at.Request is { } request)
        {
            SymbolPlace place = EndpointPlace(request.Endpoint);
            return new HoverResult(request.Endpoint.Label, CodeSymbolKind.Method, "endpoint", DocComment.Empty, "", "", "", false, [place])
            {
                SignatureParts = [new SignaturePiece(request.Endpoint.Label, "")],
                Link = new LinkHover(Requests(at.File, request), workspace.SourceTexts.TryGetValue(place.Path, out string? text) ? Preview(new TextLines(text), place.Line) : ""),
            };
        }

        TsTarget target = at.Target!;
        if (target.Package is { } package)
        {
            string shown = target.Name is "*" or "default" ? package : target.Name;
            return new HoverResult(shown, CodeSymbolKind.Unknown, "import", DocComment.Empty, "", "", package, true, []) { SignatureParts = [new SignaturePiece(shown, "")] };
        }

        List<SymbolPlace> places = PlacesOf(code, target);
        if (target.Symbol is not { } symbol)
        {
            string name = System.IO.Path.GetFileName(target.Path);
            return new HoverResult(name, CodeSymbolKind.File, "file", DocComment.Empty, "", "", "", false, places)
            {
                SignatureParts = [new SignaturePiece(name, "")],
                Link = new LinkHover(target.Path == at.File.Path ? "" : Imports(at.File, target.Path), code.TextOf(target.Path) is { } text ? Preview(new TextLines(text), 1) : ""),
            };
        }

        string container = ContainerOf(code, target);
        string head = symbol.Kind is CodeSymbolKind.Property or CodeSymbolKind.Parameter or CodeSymbolKind.EnumMember or CodeSymbolKind.TypeParameter or CodeSymbolKind.Constructor
            || symbol is { Kind: CodeSymbolKind.Method, Word: "method" } ? "" : symbol.Word + " ";
        string before = container.Length > 0 && head.Length == 0 ? container + "." : "";
        string rest = symbol.Detail.StartsWith(symbol.Name, StringComparison.Ordinal) ? symbol.Detail[symbol.Name.Length..] : "";
        SignaturePiece[] pieces = [new(head, ClassificationTypeNames.Keyword), new(before, ""), new(symbol.Name, NameClassification(symbol.Kind)), new(rest, "")];
        return new HoverResult(string.Concat(pieces.Select(p => p.Text)), symbol.Kind, symbol.Word, TsDoc.Read(symbol.Comment), container, "", "", false, places)
        {
            SignatureParts = [.. pieces.Where(p => p.Text.Length > 0)],
        };
    }

    /// <summary>What is at a position; null when there is nothing that means anything.</summary>
    private async Task<TypeScriptAt?> TypeScriptAtAsync(TsCode code, string path, int line, int column, CancellationToken ct)
    {
        if (code.File(path, ct) is not { } file || file.Lines.Offset(line, column) is not (>= 0 and var offset))
        {
            return null;
        }

        IReadOnlyList<TsName> names = file.NamesAt(offset);
        TsSymbol? declared = file.DeclaredAt(offset);

        // The caret between two words, "a.b" or "<A", means the one after it.
        if (names.Count > 0 || declared is not null)
        {
            TsTarget? used = names.Select(n => code.TargetOf(file, n)).FirstOrDefault(t => t is not null);
            return new TypeScriptAt(file, used ?? (declared is null ? null : code.TargetOf(file, declared)), declared is { Import: null, Word: not "import" } ? new TsTarget(path, declared) : null, null);
        }

        foreach ((int start, int length) in file.Specifiers.Where(s => offset >= s.Start && offset <= s.Start + s.Length))
        {
            return Loaded(code, file, start, length) is { } loaded ? new TypeScriptAt(file, new TsTarget(loaded, null), null, null) : null;
        }

        foreach ((TsCallSite site, TsRequest request) in await RequestsInAsync(code, file, ct).ConfigureAwait(false))
        {
            if (offset >= site.UrlStart && offset <= site.UrlStart + site.UrlLength)
            {
                return new TypeScriptAt(file, null, null, request);
            }
        }

        return null;
    }

    /// <param name="Declared">What the position itself declares: a search for uses is about that, though the same word may read a prop.</param>
    private sealed record TypeScriptAt(TsCodeFile File, TsTarget? Target, TsTarget? Declared, TsRequest? Request);

    // Usages

    private async Task<UsageSubject?> TypeScriptSubjectAsync(string path, int line, int column, CancellationToken ct)
    {
        TsCode code = workspace.TypeScript;
        if (code.File(path, ct) is not { } file)
        {
            return null;
        }

        if (await TypeScriptAtAsync(code, path, line, column, ct).ConfigureAwait(false) is not { } at)
        {
            // Anywhere else in the file: the file itself, and who imports it.
            return new UsageSubject(System.IO.Path.GetFileName(path), CodeSymbolKind.File, null, []) { TypeScript = new TsTarget(file.Path, null) };
        }

        if (at.Request is { } request)
        {
            return await ActionAsync(request.Endpoint, ct).ConfigureAwait(false) is { } action ? Subject(action) : null;
        }

        if ((at.Declared ?? at.Target) is not { } target)
        {
            return null;
        }

        string name = target.Symbol is { } symbol ? $"{symbol.Word} {symbol.Name}" : target.Package is not null ? target.Name : System.IO.Path.GetFileName(target.Path);
        return new UsageSubject(name, target.Symbol?.Kind ?? (target.Package is null ? CodeSymbolKind.File : CodeSymbolKind.Unknown), null, []) { TypeScript = target };
    }

    /// <summary>What a search can't promise to have found, in words; empty when it is complete.</summary>
    public async Task<string> NoteOnAsync(UsageSubject subject, CancellationToken ct = default)
    {
        if (subject.TypeScript is not { } target || target.Symbol is { IsTopLevel: false, Container: < 0 })
        {
            return "";
        }

        int unread = (await workspace.TypeScript.IndexAsync(ct).ConfigureAwait(false)).UnreadTypeScript;
        string missing = unread == 0 ? "" : $"{unread} TypeScript file{(unread == 1 ? "" : "s")} could not be read.";
        return target.Symbol is { Container: >= 0 } ? $"{PartialMembers} {missing}".TrimEnd() : missing;
    }

    private async Task<IReadOnlyList<Usage>> TypeScriptUsagesAsync(TsTarget target, UsageSearch search, IProgress<UsageProgress>? progress, CancellationToken ct)
    {
        TsCode code = workspace.TypeScript;
        List<Usage> definitions = [];
        if (target.Package is null)
        {
            string container = ContainerOf(code, target);
            definitions.AddRange(PlacesOf(code, target).Select(p => new Usage(p, UsageKind.Definition, container)));
        }

        if (search == UsageSearch.Bases)
        {
            return Finish(BasesOf(code, target));
        }

        IReadOnlyList<string> files = await code.CandidatesAsync(target, ct).ConfigureAwait(false);
        List<Usage> usages = search == UsageSearch.References ? definitions : [];
        int searched = 0;
        foreach (string[] batch in files.Chunk(UsageBatch))
        {
            List<Usage>[] found = new List<Usage>[batch.Length];
            await Task.Run(() => Parallel.For(0, batch.Length, new ParallelOptions { CancellationToken = ct }, i => found[i] = UsagesIn(code, batch[i], target, search, ct)), ct).ConfigureAwait(false);
            List<Usage> all = [.. found.SelectMany(f => f)];
            usages.AddRange(all);
            searched += batch.Length;
            progress?.Report(new UsageProgress(all, searched, files.Count));
        }

        // Nothing below it: Go To Implementation goes to the thing itself.
        return search == UsageSearch.Implementations && usages.Count == 0 ? Finish(definitions) : Distinct(usages);

        IReadOnlyList<Usage> Finish(List<Usage> result)
        {
            progress?.Report(new UsageProgress(result, 1, 1));
            return Distinct(result);
        }
    }

    private List<Usage> UsagesIn(TsCode code, string path, TsTarget target, UsageSearch search, CancellationToken ct)
    {
        List<Usage> usages = [];
        foreach ((TsCodeFile file, TsName name) in code.UsesIn(path, target, ct))
        {
            UsageKind? kind = search switch
            {
                UsageSearch.Callers => name.Use switch
                {
                    TsNameUse.Call => UsageKind.Call,
                    TsNameUse.Render => UsageKind.Render,
                    _ => null,
                },
                UsageSearch.Implementations => name.Use switch
                {
                    TsNameUse.Extends => UsageKind.Derived,
                    TsNameUse.Implements => UsageKind.Implementation,
                    _ => null,
                },
                _ => name.Use switch
                {
                    TsNameUse.Call => UsageKind.Call,
                    TsNameUse.Render => UsageKind.Render,
                    _ => UsageKind.Reference,
                },
            };
            if (kind is not { } used)
            {
                continue;
            }

            TsSymbol? around = Around(file, name.Start);
            if (search == UsageSearch.Implementations && around is not null)
            {
                usages.Add(new Usage(PlaceOf(file, around, around.Places[0]), used, ""));
                continue;
            }

            SymbolPlace place = PlaceAt(file, name.Start, name.Length, TextOf(file, name), target.Symbol?.Kind ?? CodeSymbolKind.File);
            usages.Add(new Usage(place, used, around is null ? System.IO.Path.GetFileName(file.Path) : Enclosing(file, around)));
        }

        if (target is { Symbol: null, Package: null } && search == UsageSearch.References && code.File(path, ct) is { } importer)
        {
            foreach ((int start, int length) in importer.Specifiers.Where(s => Loaded(code, importer, s.Start, s.Length) == target.Path))
            {
                usages.Add(new Usage(PlaceAt(importer, start, length, importer.Text.Substring(start, length), CodeSymbolKind.File), UsageKind.Load, Imports(importer, target.Path)));
            }
        }

        return usages;
    }

    /// <summary>What a class or an interface extends or implements, and what that does in turn.</summary>
    private List<Usage> BasesOf(TsCode code, TsTarget target)
    {
        List<Usage> bases = [];
        Queue<TsTarget> next = new([target]);
        HashSet<(string, int)> seen = [(target.Path, target.Symbol?.Id ?? -1)];
        while (next.TryDequeue(out TsTarget? one) && bases.Count < 50)
        {
            if (one.Symbol is not { Kind: CodeSymbolKind.Class or CodeSymbolKind.Interface } type || code.File(one.Path) is not { } file)
            {
                continue;
            }

            foreach (TsName name in file.Names.Where(n => n.Use is TsNameUse.Extends or TsNameUse.Implements && type.Places.Exists(p => n.Start >= p.Start && n.Start < p.To) && Around(file, n.Start)?.Id == type.Id))
            {
                if (code.TargetOf(file, name) is { Symbol: { } found } above && seen.Add((above.Path, found.Id)))
                {
                    bases.AddRange(PlacesOf(code, above).Select(p => new Usage(p, UsageKind.Base, "")));
                    next.Enqueue(above);
                }
            }
        }

        return bases;
    }

    /// <summary>TypeScript that requests a controller action.</summary>
    private async Task<List<Usage>> RequestUsagesAsync(ISymbol symbol, CancellationToken ct)
    {
        if (symbol is not IMethodSymbol || !workspace.HasTypeScript || DeclarationPlace(symbol) is not { } place)
        {
            return [];
        }

        // Most methods are no endpoint, and don't wait for the TypeScript to be read.
        ApiEndpoints endpoints = (await workspace.WebAsync(ct).ConfigureAwait(false)).Endpoints;
        List<ApiEndpoint> own = [.. endpoints.In(place.Path).Where(e => IsAction(e, symbol.Name, place.Line))];
        if (own.Count == 0)
        {
            return [];
        }

        TsCode code = workspace.TypeScript;
        List<Usage> usages = [];
        foreach (TsRequest request in (await code.RequestsAsync(endpoints, null, ct).ConfigureAwait(false)).Where(r => own.Contains(r.Endpoint)))
        {
            if (code.File(request.Path, ct) is not { } file)
            {
                continue;
            }

            TsCallSite? site = TsCode.SiteOf(file, request.Request);
            string line = file.Lines.LineText(request.Request.Line);
            int indent = line.Length - line.TrimStart().Length;
            (int start, int length) = site is null ? (file.Lines.Offset(request.Request.Line, indent), line.Length - indent)
                : site.UrlStart >= 0 ? (site.UrlStart, site.UrlLength) : (site.Start, site.Length);
            usages.Add(new Usage(PlaceAt(file, start, length, request.Endpoint.Label, CodeSymbolKind.Method), UsageKind.Request, Requests(file, request)));
        }

        return usages;
    }

    private static bool IsAction(ApiEndpoint endpoint, string name, int line) => line >= endpoint.StartLine && line <= endpoint.EndLine && endpoint.Name.EndsWith("." + name, StringComparison.Ordinal);

    private async Task<ISymbol?> ActionAsync(ApiEndpoint endpoint, CancellationToken ct)
    {
        SymbolPlace place = EndpointPlace(endpoint);
        return (await SymbolsAtAsync(place.Path, place.Line, place.Column, ct).ConfigureAwait(false)).FirstOrDefault(s => s is IMethodSymbol && s.Name == place.Name);
    }

    // Places

    private async Task<List<(TsCallSite Site, TsRequest Request)>> RequestsInAsync(TsCode code, TsCodeFile file, CancellationToken ct)
    {
        // Reading every file to resolve one address is only worth it when there is an address.
        if (!file.Calls.Values.Any(c => c.UrlStart >= 0 && file.Text.AsSpan(c.UrlStart, c.UrlLength).Contains('/')))
        {
            return [];
        }

        ApiEndpoints endpoints = (await workspace.WebAsync(ct).ConfigureAwait(false)).Endpoints;
        List<(TsCallSite, TsRequest)> found = [];
        foreach (TsRequest request in endpoints.IsEmpty ? [] : await code.RequestsAsync(endpoints, file.Path, ct).ConfigureAwait(false))
        {
            if (TsCode.SiteOf(file, request.Request) is { UrlStart: >= 0 } site)
            {
                found.Add((site, request));
            }
        }

        return found;
    }

    private static string? Loaded(TsCode code, TsCodeFile file, int start, int length) => code.Resolve(file.Path, file.Text.Substring(start, length));

    private static string Imports(TsCodeFile file, string path) => $"`{System.IO.Path.GetFileName(file.Path)}` imports `{TypeScriptEdges.ShortName(path)}`";

    private static string Requests(TsCodeFile file, TsRequest request) => $"`{System.IO.Path.GetFileName(file.Path)}` calls `{request.Endpoint.Label}` (`{request.Endpoint.Name}`)";

    private static string TextOf(TsCodeFile file, TsName name) => file.Text.Substring(name.Start, name.Length);

    /// <summary>Every place a target is declared, the first the best to open; never empty for what is in the repository.</summary>
    private List<SymbolPlace> PlacesOf(TsCode code, TsTarget target) =>
        target.Symbol is { } symbol && code.File(target.Path) is { } file ? [.. symbol.Places.Select(p => PlaceOf(file, symbol, p))] : [FilePlace(target.Path)];

    private SymbolPlace FilePlace(string path)
    {
        string text = workspace.TypeScript.TextOf(path) ?? workspace.WebTexts.GetValueOrDefault(path) ?? "";
        int end = text.AsSpan(0, Math.Min(text.Length, MaxLineText)).IndexOfAny('\r', '\n');
        return new SymbolPlace(path, 1, 0, 0, end < 0 ? text[..Math.Min(text.Length, MaxLineText)] : text[..end], System.IO.Path.GetFileName(path), CodeSymbolKind.File, "", change.InChange(path), change.IsChangedLine(path, 1));
    }

    private SymbolPlace PlaceOf(TsCodeFile file, TsSymbol symbol, TsSpan span) =>
        PlaceAt(file, span.Start, span.Length, symbol.Name, symbol.Kind) with { Container = symbol.Container >= 0 ? FullName(file, file.Symbols[symbol.Container]) : "" };

    private SymbolPlace PlaceAt(TsCodeFile file, int start, int length, string name, CodeSymbolKind kind)
    {
        (int line, int column) = file.Lines.Position(start);
        return new SymbolPlace(file.Path, line, column, OneLine(file, start, length), file.Lines.LineText(line, MaxLineText), name, kind, "", change.InChange(file.Path), change.IsChangedLine(file.Path, line));
    }

    /// <summary>A controller's action at its name; a minimal API where it is mapped.</summary>
    private SymbolPlace EndpointPlace(ApiEndpoint endpoint)
    {
        TextLines lines = new(workspace.SourceTexts.GetValueOrDefault(endpoint.File) ?? "");
        string name = endpoint.Name.Split('.')[^1];
        for (int line = endpoint.StartLine; line <= endpoint.EndLine; line++)
        {
            string text = lines.LineText(line);
            int at = text.IndexOf(name + "(", StringComparison.Ordinal);
            if (at > 0 && !char.IsLetterOrDigit(text[at - 1]) && text[at - 1] is not ('[' or '_'))
            {
                return Place(line, at, name);
            }
        }

        return Place(endpoint.StartLine, 0, endpoint.Name);

        SymbolPlace Place(int line, int column, string shown) => new(endpoint.File, line, column, column == 0 ? 0 : name.Length, lines.LineText(line, MaxLineText), shown, CodeSymbolKind.Method,
            endpoint.Name.Contains('.', StringComparison.Ordinal) ? endpoint.Name.Split('.')[0] : "", change.InChange(endpoint.File), change.IsChangedLine(endpoint.File, line));
    }

    private static int OneLine(TsCodeFile file, int start, int length)
    {
        int end = file.Lines.LineEnd(file.Lines.Position(start).Line);
        return Math.Max(0, Math.Min(length, end - start));
    }

    private static string Preview(TextLines lines, int from) =>
        string.Join('\n', Enumerable.Range(from, Math.Max(0, Math.Min(6, lines.Count - from + 1))).Select(l => lines.LineText(l, MaxLineText))).TrimEnd();

    private static string ContainerOf(TsCode code, TsTarget target) =>
        target.Symbol is { Container: >= 0 and var id } && code.File(target.Path) is { } file ? FullName(file, file.Symbols[id]) : "";

    private static string FullName(TsCodeFile file, TsSymbol symbol)
    {
        string name = symbol.Name;
        for (int hops = 0; symbol.Container >= 0 && hops < 10; hops++)
        {
            symbol = file.Symbols[symbol.Container];
            name = symbol.Name.Length == 0 ? name : $"{symbol.Name}.{name}";
        }

        return name;
    }

    /// <summary>"OrdersPage.load" for a function inside a component.</summary>
    private static string Enclosing(TsCodeFile file, TsSymbol symbol)
    {
        string name = FullName(file, symbol);
        while (symbol is { IsTopLevel: false, Container: < 0 } && Around(file, symbol.Places[0].From, symbol.Places[0].To - symbol.Places[0].From) is { } outer)
        {
            symbol = outer;
            name = $"{FullName(file, symbol)}.{name}";
        }

        return name;
    }

    /// <summary>The innermost function, type or member an offset is in, of those longer than <paramref name="over"/>.</summary>
    private static TsSymbol? Around(TsCodeFile file, int offset, int over = 0)
    {
        TsSymbol? best = null;
        int size = int.MaxValue;
        foreach (TsSymbol symbol in file.Symbols.Where(s => s.Name.Length > 0 && s.Import is null && (s.IsTopLevel || s.Container >= 0 || s.Kind is CodeSymbolKind.LocalFunction or CodeSymbolKind.Method)))
        {
            foreach (TsSpan span in symbol.Places.Where(p => offset >= p.From && offset < p.To && p.To - p.From > over && p.To - p.From < size))
            {
                (best, size) = (symbol, span.To - span.From);
            }
        }

        return best;
    }
}
